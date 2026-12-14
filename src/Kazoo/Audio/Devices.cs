using System.Collections.Concurrent;
using System.Diagnostics;
using Kazoo.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Kazoo.Audio;

public sealed record DeviceInfo(string Id, string Name, bool Default, bool Virtual);

/// <summary>A virtual cable: what Kazoo plays into, and the microphone that comes out on the other side.</summary>
public sealed record CableInfo(string Id, string Name, string MicId, string MicName);

/// <summary>Finds playback devices, microphones and virtual cables.</summary>
public static class Devices
{
    // Matched against the adapter name, the part Windows shows in brackets
    private static readonly string[] VirtualAdapters =
    {
        "VB-Audio", "VoiceMeeter", "Virtual Audio Cable", "Virtual Cable", "Steam Streaming", "Oculus Virtual", "Virtual Desktop", "VAC ", "Wave Link", "SteelSeries Sonar",
    };
    private static readonly string[] CableAdapters = { "VB-Audio Virtual Cable", "VB-Audio Cable", "Virtual Audio Cable", "Steam Streaming Microphone", "VoiceMeeter" };

    private sealed record Entry(string Id, string Name, string Adapter)
    {
        public bool Virtual => VirtualAdapters.Any(v => Adapter.Contains(v, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly ConcurrentDictionary<string, Entry> Names = new();

    internal static void Forget(string id) => Names.TryRemove(id, out _);

    private static List<Entry> Find(DataFlow flow, DeviceState state = DeviceState.Active)
    {
        using var en = new MMDeviceEnumerator();
        var ids = new List<string>();
        foreach (var d in en.EnumerateAudioEndPoints(flow, state))
            using (d)
                ids.Add(d.ID);
        return ids.Select(id => Names.GetOrAdd(id, Read)).ToList();
    }

    private static Entry Read(string id)
    {
        try
        {
            var (name, adapter) = DeviceNames.Read(id);
            return new Entry(id, name, adapter);
        }
        catch (Exception ex)
        {
            Log.Warn($"A device name couldn't be read: {ex.Message}");
            return new Entry(id, "Unknown device", "");
        }
    }

    public static List<DeviceInfo> List(DataFlow flow)
    {
        using var en = new MMDeviceEnumerator();
        string? standard = DefaultId(en, flow);
        return Find(flow).Select(d => new DeviceInfo(d.Id, d.Name, d.Id == standard, d.Virtual)).ToList();
    }

    private static string? DefaultId(MMDeviceEnumerator en, DataFlow flow, Role role = Role.Multimedia)
    {
        if (!en.HasDefaultAudioEndpoint(flow, role)) return null;
        using var d = en.GetDefaultAudioEndpoint(flow, role);
        return d.ID;
    }

    /// <summary>The device to use: the chosen one, else the Windows default, else anything real. Never the cable itself.</summary>
    public static string? Resolve(DataFlow flow, string chosen)
    {
        using var en = new MMDeviceEnumerator();
        var active = Find(flow);
        if (chosen.Length > 0 && active.Any(d => d.Id == chosen)) return chosen;
        foreach (string? id in new[] { DefaultId(en, flow), DefaultId(en, flow, Role.Communications) })
            if (active.FirstOrDefault(d => d.Id == id) is { Virtual: false } d) return d.Id;
        return active.FirstOrDefault(d => !d.Virtual)?.Id;
    }

    public static List<CableInfo> Cables()
    {
        if (AudioEngine.Silent) return Environment.GetEnvironmentVariable("KAZOO_NO_CABLE") == "1" ? new() : new() { new("test", "CABLE Input (VB-Audio Virtual Cable)", "", "CABLE Output (VB-Audio Virtual Cable)") };
        var mics = Find(DataFlow.Capture);
        var found = new List<(int Rank, CableInfo Cable)>();
        foreach (var d in Find(DataFlow.Render))
        {
            int rank = Array.FindIndex(CableAdapters, c => d.Adapter.Contains(c, StringComparison.OrdinalIgnoreCase));
            if (rank < 0 || mics.FirstOrDefault(m => m.Adapter == d.Adapter) is not { } mic) continue;
            if (d.Name.Contains("16ch", StringComparison.OrdinalIgnoreCase)) rank += 10; // VB-CABLE's second input
            found.Add((rank, new CableInfo(d.Id, d.Name, mic.Id, mic.Name)));
        }
        return found.OrderBy(f => f.Rank).Select(f => f.Cable).ToList();
    }

    /// <summary>The plain VB-CABLE, the one Kazoo can install.</summary>
    public static CableInfo? OwnCable()
    {
        var ids = Find(DataFlow.Render).Where(IsOwn).Select(d => d.Id).ToHashSet();
        return Cables().FirstOrDefault(c => ids.Contains(c.Id));
    }

    private static bool IsOwn(Entry d) => d.Adapter.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase);

    /// <summary>VB-CABLE has a second input with 16 channels that nothing here needs.</summary>
    public static List<string> ExtraCableInputs(bool active) =>
        Find(DataFlow.Render, active ? DeviceState.Active : DeviceState.Disabled).Where(d => IsOwn(d) && d.Name.Contains("16ch", StringComparison.OrdinalIgnoreCase)).Select(d => d.Id).ToList();

    /// <summary>The cable with this playback side, or null when it isn't there (anymore).</summary>
    public static CableInfo? Cable(string id) => id.Length == 0 ? null : Cables().FirstOrDefault(c => c.Id == id);

    /// <summary>Programs on the virtual mic, programs on another mic, and programs that play into the cable as if it were a speaker.</summary>
    public static object Connections(CableInfo? cable)
    {
        if (cable == null) return new { here = new List<string>(), elsewhere = new List<string>(), speaker = new List<string>() };
        return new
        {
            here = Listeners(cable.MicId),
            elsewhere = Find(DataFlow.Capture).Where(d => d.Id != cable.MicId).SelectMany(d => Listeners(d.Id)).Distinct().ToList(),
            speaker = Listeners(cable.Id),
        };
    }

    /// <summary>Names of the programs that have this device open right now.</summary>
    public static List<string> Listeners(string micId)
    {
        var names = new List<string>();
        if (micId.Length == 0) return names;
        try
        {
            using var en = new MMDeviceEnumerator();
            using var mic = en.GetDevice(micId);
            var sessions = mic.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State != AudioSessionState.AudioSessionStateActive) continue;
                int pid = (int)session.GetProcessID;
                if (pid == 0 || pid == Environment.ProcessId) continue;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (!names.Contains(process.ProcessName)) names.Add(process.ProcessName);
                }
                catch (ArgumentException) { }
            }
        }
        catch (Exception) { } // unplugged while we looked
        return names;
    }
}

/// <summary>Tells when devices come, go or become the default.</summary>
internal sealed class DeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _en = new();
    private readonly System.Threading.Timer _settle;

    public DeviceWatcher(Action changed)
    {
        _settle = new System.Threading.Timer(_ => changed());
        _en.RegisterEndpointNotificationCallback(this);
    }

    private void Touch() => _settle.Change(500, Timeout.Infinite); // plugging in a headset raises a dozen of these

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Touch();
    public void OnDeviceAdded(string deviceId)
    {
        Devices.Forget(deviceId);
        Touch();
    }


    public void OnDeviceRemoved(string deviceId) => Touch();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string deviceId) => Touch();
    public void OnPropertyValueChanged(string deviceId, NAudio.CoreAudioApi.PropertyKey key) => Devices.Forget(deviceId); // perhaps renamed

    public void Dispose()
    {
        try { _en.UnregisterEndpointNotificationCallback(this); } catch { }
        _settle.Dispose();
        _en.Dispose();
    }
}
