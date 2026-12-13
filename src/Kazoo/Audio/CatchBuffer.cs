using System.Diagnostics;
using System.Runtime.InteropServices;
using Kazoo.Core;

namespace Kazoo.Audio;

/// <summary>
/// Remembers the last seconds of what the PC played, so a moment can become a pad after it happened. It lives in memory
/// only and is overwritten all the time; nothing is written to disk until you press the hotkey. Kazoo's own sounds are left out.
/// </summary>
internal sealed class CatchBuffer : IDisposable
{
    private const int MaxSeconds = 60;
    private readonly object _gate = new();
    private readonly short[] _ring = new short[Clip.Rate * 2 * MaxSeconds];
    private long _written;
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private string _source = "";

    public bool Running { get; private set; }
    public string? Problem { get; private set; }
    public float Level { get; private set; }

    public static bool Supported => ProcessLoopback.Supported;

    public void Configure(bool on, string source)
    {
        if (on && _thread != null && source == _source) return;
        Stop();
        _source = source;
        if (!on || !Supported) return;
        var stop = _stop = new CancellationTokenSource();
        _thread = new Thread(() => Run(stop.Token)) { IsBackground = true, Name = "catch" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Stop()
    {
        _stop?.Cancel();
        _thread?.Join(1500);
        _thread = null;
        Running = false;
        Problem = null;
        Level = 0;
        lock (_gate)
        {
            Array.Clear(_ring);
            _written = 0;
        }
    }

    private void Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            int target = _source == "discord" ? ProcessLoopback.FindRoot("Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe", "Vesktop.exe") : 0;
            if (_source == "discord" && target == 0)
            {
                Running = false;
                Problem = "Discord isn't running";
                stop.WaitHandle.WaitOne(3000);
                continue;
            }
            try { Capture(target, stop); }
            catch (Exception ex)
            {
                Log.Warn($"Catch stopped: {ex.Message}");
                Problem = "Windows doesn't let Kazoo listen right now";
            }
            Running = false;
            stop.WaitHandle.WaitOne(2000);
        }
    }

    private void Capture(int target, CancellationToken stop)
    {
        var client = target == 0 ? ProcessLoopback.Open(Environment.ProcessId, exclude: true) : ProcessLoopback.Open(target);
        using var signal = new AutoResetEvent(false);
        using var program = target == 0 ? null : Process.GetProcessById(target);
        IntPtr format = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
        IAudioCaptureClient? reader = null;
        try
        {
            Marshal.StructureToPtr(new WaveFormatEx
            {
                wFormatTag = 1, nChannels = 2, nSamplesPerSec = Clip.Rate, wBitsPerSample = 16, nBlockAlign = 4, nAvgBytesPerSec = Clip.Rate * 4,
            }, format, false);
            client.Initialize(0, Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK | ProcessLoopback.AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                                 Wasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | Wasapi.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 2_000_000, 0, format, IntPtr.Zero);
            client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle());
            var iid = Wasapi.IID_IAudioCaptureClient;
            client.GetService(ref iid, out object service);
            reader = (IAudioCaptureClient)service;
            client.Start();
            Running = true;
            Problem = null;
            var last = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested)
            {
                signal.WaitOne(200);
                if (program is { HasExited: true }) return;
                while (reader.GetNextPacketSize(out uint size) == 0 && size > 0)
                {
                    Marshal.ThrowExceptionForHR(reader.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
                    // Windows sends nothing while nothing plays. Put the pause back so the timing stays true.
                    double pause = last.Elapsed.TotalSeconds - (double)frames / Clip.Rate;
                    if (pause > 0.15) Append(IntPtr.Zero, (int)(Math.Min(pause, MaxSeconds) * Clip.Rate));
                    Append((flags & Wasapi.AUDCLNT_BUFFERFLAGS_SILENT) != 0 ? IntPtr.Zero : data, (int)frames);
                    reader.ReleaseBuffer(frames);
                    last.Restart();
                }
            }
            client.Stop();
        }
        finally
        {
            Marshal.FreeHGlobal(format);
            if (reader != null) Marshal.ReleaseComObject(reader);
            Marshal.ReleaseComObject(client);
        }
    }

    private void Append(IntPtr data, int frames)
    {
        int peak = 0;
        lock (_gate)
        {
            for (int i = 0; i < frames * 2; i++)
            {
                short v = data == IntPtr.Zero ? (short)0 : Marshal.ReadInt16(data, i * 2);
                _ring[_written++ % _ring.Length] = v;
                peak = Math.Max(peak, Math.Abs((int)v));
            }
        }
        Level = Math.Max(peak / 32768f, Level * 0.8f);
    }

    /// <summary>The last seconds, oldest first. Empty when nothing was heard in them.</summary>
    public short[] Take(int seconds)
    {
        lock (_gate)
        {
            long count = Math.Min(_written, Math.Min(seconds, MaxSeconds) * (long)Clip.Rate * 2);
            var data = new short[count];
            for (long i = 0; i < count; i++) data[i] = _ring[(_written - count + i) % _ring.Length];
            return data.Any(v => Math.Abs((int)v) > 120) ? data : Array.Empty<short>();
        }
    }

    public void Dispose() => Stop();
}
