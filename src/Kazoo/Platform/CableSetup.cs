using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Kazoo.Audio;
using Kazoo.Core;
using NAudio.CoreAudioApi;

namespace Kazoo.Platform;

/// <summary>
/// Gets the virtual mic onto the PC in one go. VB-CABLE comes straight from VB-Audio, whose license allows apps to
/// install it silently as long as people can see where it's from and that it is donationware. Only this exact file runs:
/// the checksum is pinned.
/// </summary>
public static class CableSetup
{
    private const string Url = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip";
    private const string Sha256 = "BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90";
    private const int CancelledByUser = 1223;
    private const string MicName = "Kazoo Mic", FeedName = "Kazoo internal, do not pick";

    /// <returns>ready, restart (installed, but Windows shows it after a restart) or cancelled.</returns>
    public static async Task<string> Install(Action<string> report)
    {
        string folder = Path.Combine(AppPaths.LocalDataDir, "vbcable");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        try
        {
            report("download");
            byte[] pack;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                pack = await http.GetByteArrayAsync(Url);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new InvalidOperationException("VB-Audio's website couldn't be reached. Check your connection and try again.", ex);
            }
            if (Convert.ToHexString(SHA256.HashData(pack)) != Sha256)
                throw new InvalidOperationException("The download isn't the file Kazoo knows, so it wasn't used. You can get VB-CABLE from its website instead.");
            using (var zip = new ZipArchive(new MemoryStream(pack))) zip.ExtractToDirectory(folder);

            // Windows likes to make a new device the default one. What you hear should stay where it was.
            var speakers = DefaultDevices.Get(DataFlow.Render);
            var mics = DefaultDevices.Get(DataFlow.Capture);

            report("install");
            try
            {
                using var setup = Process.Start(new ProcessStartInfo(Path.Combine(folder, "VBCABLE_Setup_x64.exe"), "-i -h")
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = folder,
                })!;
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
                try { await setup.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException) { throw new InvalidOperationException("The VB-CABLE setup didn't finish. Restart the PC and try again."); }
                Log.Info($"VB-CABLE setup finished with {setup.ExitCode}");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == CancelledByUser)
            {
                return "cancelled";
            }

            report("wait");
            bool found = false;
            for (int i = 0; i < 40 && !found; i++)
            {
                await Task.Delay(500);
                found = Devices.OwnCable() != null;
            }
            await Task.Delay(1000);
            if (found) Tidy(true);
            DefaultDevices.Set(speakers);
            DefaultDevices.Set(mics);
            return found ? "ready" : "restart";
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    /// <summary>True for the cable Kazoo installed. The name gives it away even when the settings are gone.</summary>
    public static bool IsOurs(Settings settings) => MicSwitch.Allowed && Devices.OwnCable() is { } cable && (settings.OwnsCable || cable.MicName.StartsWith(MicName));

    /// <summary>Takes the cable off the PC again with VB-Audio's own setup, which keeps a copy of itself in Program Files.</summary>
    /// <returns>removed, restart (gone after a restart) or cancelled.</returns>
    public static string Remove()
    {
        Tidy(false); // if it stays after all, then under its own name
        string setupExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VB", "CABLE", "VBCABLE_Setup_x64.exe");
        if (!File.Exists(setupExe)) throw new InvalidOperationException("VB-Audio's setup isn't where it should be.");
        var speakers = DefaultDevices.Get(DataFlow.Render);
        var mics = DefaultDevices.Get(DataFlow.Capture);
        try
        {
            using var setup = Process.Start(new ProcessStartInfo(setupExe, "-u -h") { UseShellExecute = true, Verb = "runas" })!;
            if (!setup.WaitForExit(120_000)) throw new InvalidOperationException("The VB-CABLE setup didn't finish.");
            Log.Info($"VB-CABLE removal finished with {setup.ExitCode}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == CancelledByUser)
        {
            return "cancelled";
        }
        bool gone = false;
        for (int i = 0; i < 20 && !gone; i++)
        {
            Thread.Sleep(500);
            gone = Devices.OwnCable() == null;
        }
        DefaultDevices.Set(speakers);
        DefaultDevices.Set(mics);
        return gone ? "removed" : "restart";
    }

    /// <summary>Version 1.0.0 called the playback side "Kazoo Feed", which people took for a second mic or a speaker.</summary>
    public static void RenameOld(Settings settings)
    {
        if (MicSwitch.Allowed && settings.OwnsCable && Devices.OwnCable() is { } cable && !cable.Name.StartsWith(FeedName)) Tidy(true);
    }

    /// <summary>
    /// Leaves one clearly named mic instead of three devices nobody can tell apart. Only for a cable that Kazoo installed;
    /// one that was there before may be in use for something else.
    /// </summary>
    public static void Tidy(bool on)
    {
        try
        {
            if (Devices.OwnCable() is not { } cable) return;
            DefaultDevices.Rename(cable.MicId, on ? MicName : "CABLE Output");
            DefaultDevices.Rename(cable.Id, on ? FeedName : "CABLE Input");
            foreach (string extra in Devices.ExtraCableInputs(active: on)) DefaultDevices.Show(extra, !on);
            foreach (string id in new[] { cable.Id, cable.MicId }) Devices.Forget(id);
        }
        catch (Exception ex) { Log.Warn($"Naming the virtual mic failed: {ex.Message}"); }
    }
}

/// <summary>Reads and sets the Windows default devices, like picking them in the sound settings.</summary>
internal static class DefaultDevices
{
    private static readonly Role[] Roles = { Role.Console, Role.Multimedia, Role.Communications };

    public static string?[] Get(DataFlow flow)
    {
        using var en = new MMDeviceEnumerator();
        return Roles.Select(role =>
        {
            if (!en.HasDefaultAudioEndpoint(flow, role)) return null;
            using var d = en.GetDefaultAudioEndpoint(flow, role);
            return d.ID;
        }).ToArray();
    }

    /// <summary>One device per role. Null leaves a role alone, and so does a device that isn't there anymore.</summary>
    public static void Set(string?[] ids)
    {
        using var en = new MMDeviceEnumerator();
        var active = en.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active).Select(d => { using (d) return d.ID; }).ToHashSet();
        var config = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"))!)!;
        try
        {
            for (int i = 0; i < Roles.Length && i < ids.Length; i++)
            {
                if (ids[i] is not { } id || !active.Contains(id)) continue;
                int hr = config.SetDefaultEndpoint(id, (int)Roles[i]);
                if (hr != 0) Log.Warn($"Windows didn't change the default device: 0x{hr:X8}");
            }
        }
        finally { Marshal.ReleaseComObject(config); }
    }

    /// <summary>Renames a device the way the Windows sound panel does. The maker's name stays behind it in brackets.</summary>
    public static bool Rename(string id, string name) => With(config =>
    {
        var key = new Audio.PropertyKey { Group = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 2 };
        var value = new PropVariant { vt = 31 /* VT_LPWSTR */, pointer = Marshal.StringToCoTaskMemUni(name) };
        try { return config.SetPropertyValue(id, 0, ref key, ref value); }
        finally { Marshal.FreeCoTaskMem(value.pointer); }
    });

    /// <summary>Same as "Disable" and "Enable" in the sound panel.</summary>
    public static bool Show(string id, bool visible) => With(config => config.SetEndpointVisibility(id, visible ? 1 : 0));

    private static bool With(Func<IPolicyConfig, int> action)
    {
        var config = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"))!)!;
        try
        {
            int hr = action(config);
            if (hr != 0) Log.Warn($"Windows refused a device change: 0x{hr:X8}");
            return hr == 0;
        }
        finally { Marshal.ReleaseComObject(config); }
    }

    // Not documented by Microsoft, but the same since Windows 7 and what audio switchers use
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int effects, ref Audio.PropertyKey key, ref PropVariant value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}

/// <summary>
/// While Kazoo runs, the virtual mic is the Windows default, so Discord picks up your voice and your sounds without any
/// setting. The real mic is remembered on disk and comes back when Kazoo closes, or at the next start after a crash.
/// </summary>
public sealed class MicSwitch
{
    private readonly Func<Settings> _settings;
    private readonly object _gate = new();
    private const int MostFights = 5;
    private string _appliedFor = "";
    private bool _over;
    private readonly Queue<DateTime> _taken = new();

    /// <summary>Isolated test runs leave the real Windows settings alone.</summary>
    internal static bool Allowed => !AppPaths.IsIsolatedTestRun || Environment.GetEnvironmentVariable("KAZOO_REAL_MIC") == "1";

    public MicSwitch(Func<Settings> settings) => _settings = settings;

    /// <summary>The mic that was the default before Kazoo took over.</summary>
    public string? RealMic => _settings().RealMics?.FirstOrDefault(id => id != null);

    /// <summary>
    /// Windows can make the cable the speaker for calls when it is installed. The others would then come back through your
    /// own mic, and Discord's echo cancellation cuts your voice to pieces.
    /// </summary>
    public static void KeepOffSpeakers(string cable, string? headphones)
    {
        if (!Allowed || headphones == null) return;
        try
        {
            var now = DefaultDevices.Get(DataFlow.Render);
            if (!now.Contains(cable)) return;
            string real = now.FirstOrDefault(id => id != null && id != cable) ?? headphones;
            DefaultDevices.Set(now.Select(id => id == cable ? real : null).ToArray());
            Log.Info("The cable was the Windows speaker, the real one is back");
        }
        catch (Exception ex) { Log.Warn($"Checking the default speaker failed: {ex.Message}"); }
    }

    /// <summary>
    /// Called again and again: other programs and Windows itself change the default too, above all right after Windows started,
    /// and then Discord opens with the wrong mic.
    /// </summary>
    /// <param name="cableMic">The microphone side of the cable while it runs, else null.</param>
    public void Apply(string? cableMic)
    {
        if (!Allowed) return;
        lock (_gate)
        {
            string wanted = _settings().AutoMic ? cableMic ?? "" : "";
            if (_over || wanted.Length == 0 && _appliedFor.Length == 0 && _settings().RealMics == null) return;
            try
            {
                if (wanted.Length == 0)
                {
                    RestoreNow();
                    return;
                }
                var now = DefaultDevices.Get(DataFlow.Capture);
                if (now.Any(id => id != wanted && id != null))
                {
                    bool again = _appliedFor == wanted;
                    while (_taken.TryPeek(out var first) && DateTime.UtcNow - first > TimeSpan.FromMinutes(2)) _taken.Dequeue();
                    if (_taken.Count >= MostFights) return; // something else insists, so don't flip back and forth all day
                    _taken.Enqueue(DateTime.UtcNow);
                    var before = _settings().RealMics;
                    _settings().RealMics = now.Select((id, i) => id == wanted ? before?.ElementAtOrDefault(i) : id).ToArray();
                    _settings().Save(); // first on disk, then switched: a crash in between must not lose it
                    DefaultDevices.Set(new[] { wanted, wanted, wanted });
                    Log.Info(again ? "Something changed the default mic, the virtual one is back" : "The virtual mic is the Windows default now");
                }
                _appliedFor = wanted;
            }
            catch (Exception ex) { Log.Warn($"Switching the default mic failed: {ex.Message}"); }
        }
    }

    public void Restore()
    {
        if (!Allowed) return;
        lock (_gate)
        {
            _over = true;
            try { RestoreNow(); }
            catch (Exception ex) { Log.Warn($"Bringing the real mic back failed: {ex.Message}"); }
        }
    }

    private void RestoreNow()
    {
        _appliedFor = "";
        var s = _settings();
        if (s.RealMics is not { } real) return;
        // Only where the cable is still the default. A mic picked by hand in the meantime stays.
        string? cable = Devices.Cable(s.CableId)?.MicId;
        var now = DefaultDevices.Get(DataFlow.Capture);
        DefaultDevices.Set(real.Select((id, i) => cable == null || now.ElementAtOrDefault(i) == cable ? id : null).ToArray());
        if (cable != null && DefaultDevices.Get(DataFlow.Capture).Contains(cable) && Devices.Resolve(DataFlow.Capture, "") is { } other)
        {
            // The old mic was unplugged meanwhile. Any real one beats a cable that nobody feeds.
            DefaultDevices.Set(DefaultDevices.Get(DataFlow.Capture).Select(id => id == cable ? other : null).ToArray());
        }
        s.RealMics = null;
        s.Save();
        Log.Info("The real mic is the Windows default again");
    }
}
