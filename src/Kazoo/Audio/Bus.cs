using System.Diagnostics;
using System.Runtime.InteropServices;
using Kazoo.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Kazoo.Audio;

/// <summary>Asks Windows to run the current thread like other audio software does, so a busy game doesn't make sounds crackle.</summary>
internal static class AudioThread
{
    [ThreadStatic] private static bool _raised;

    public static void Raise()
    {
        if (_raised) return;
        _raised = true;
        uint task = 0;
        if (AvSetMmThreadCharacteristics("Pro Audio", ref task) == IntPtr.Zero) Thread.CurrentThread.Priority = ThreadPriority.Highest;
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW")]
    private static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
}

/// <summary>One output with everything that plays into it: your headphones, or the cable to Discord.</summary>
internal sealed class Bus : ISampleProvider, IDisposable
{
    private readonly string _name;
    private readonly object _gate = new();
    private readonly List<VoicePlayer> _players = new();
    private readonly Limiter _limiter = new();
    private WasapiOut? _out;
    private MMDevice? _device;
    private CancellationTokenSource? _silent;
    private float[] _mix = new float[4096];

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2);
    public string? DeviceId { get; private set; }
    public bool Running { get; private set; }
    public float Volume { get; set; } = 1;
    public float Level { get; private set; }
    /// <summary>Multiplied onto the sounds, for keeping them down while you talk.</summary>
    public Func<int, float>? SoundGain { get; set; }
    /// <summary>Adds more on top of the sounds after the volume, like the microphone.</summary>
    public Action<float[], int, int>? Extra { get; set; }
    public event Action? Failed;

    public Bus(string name) => _name = name;

    public void Start(string? deviceId)
    {
        if (Running && deviceId == DeviceId) return;
        Stop();
        DeviceId = deviceId;
        if (deviceId == null) return;
        if (AudioEngine.Silent)
        {
            StartSilent();
            return;
        }
        try
        {
            using var en = new MMDeviceEnumerator();
            _device = en.GetDevice(deviceId);
            var output = new WasapiOut(_device, AudioClientShareMode.Shared, true, 20);
            output.PlaybackStopped += (_, e) =>
            {
                if (output != _out) return; // an old one that was stopped on purpose
                Log.Warn($"{_name} stopped: {e.Exception?.Message ?? "no reason given"}");
                Running = false;
                Failed?.Invoke();
            };
            output.Init(this);
            _out = output;
            Running = true;
            output.Play();
            Log.Info($"{_name} running");
        }
        catch (Exception ex)
        {
            Log.Warn($"{_name} couldn't start: {ex.Message}");
            Stop();
        }
    }

    /// <summary>Runs the mixer against the clock without a sound card, so tests never make a noise.</summary>
    private void StartSilent()
    {
        var stop = _silent = new CancellationTokenSource();
        Running = true;
        new Thread(() =>
        {
            var clock = Stopwatch.StartNew();
            var buffer = new float[960];
            long done = 0;
            while (!stop.IsCancellationRequested)
            {
                while (done < clock.Elapsed.TotalSeconds * Clip.Rate)
                {
                    Read(buffer, 0, buffer.Length);
                    done += buffer.Length / 2;
                }
                Thread.Sleep(5);
            }
        }) { IsBackground = true }.Start();
    }

    public void Stop()
    {
        Running = false;
        _silent?.Cancel();
        _silent = null;
        var output = _out;
        _out = null;
        try { output?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }
        _device = null;
        lock (_gate)
        {
            foreach (var p in _players) p.Stop();
            _players.Clear();
        }
        Level = 0;
    }

    public void Add(VoicePlayer player)
    {
        lock (_gate) _players.Add(player);
    }

    public bool Has(VoicePlayer player)
    {
        lock (_gate) return _players.Contains(player);
    }

    public void SetTwist(string twist)
    {
        lock (_gate) _players.ForEach(p => p.SetTwist(twist));
    }

    public void Stop(VoicePlayer player, double seconds)
    {
        lock (_gate) player.Stop(seconds);
    }

    public int Read(float[] target, int offset, int count)
    {
        if (!AudioEngine.Silent) AudioThread.Raise();
        // NAudio passes a byte array dressed up as floats, where Array.Clear would only clear a quarter. Mixing happens in
        // a real one and is copied over at the end.
        if (_mix.Length < count) _mix = new float[count];
        var buffer = _mix;
        Array.Clear(buffer, 0, count);
        lock (_gate)
        {
            foreach (var p in _players) p.Mix(buffer, 0, count / 2);
            _players.RemoveAll(p => p.Finished);
        }
        float gain = Volume * (SoundGain?.Invoke(count / 2) ?? 1);
        for (int i = 0; i < count; i++) buffer[i] *= gain;
        Extra?.Invoke(buffer, 0, count / 2);
        _limiter.Run(buffer, 0, count);

        float peak = 0;
        for (int i = 0; i < count; i++)
        {
            peak = Math.Max(peak, Math.Abs(buffer[i]));
            target[offset + i] = buffer[i];
        }
        Level = Math.Max(peak, Level * 0.85f);
        return count;
    }

    public void Dispose() => Stop();
}

/// <summary>
/// The microphone, buffered for the cable. Two sound cards drift apart by a few samples every second, so the reading side
/// runs a touch faster or slower to keep the delay at about 30 ms instead of crackling every few minutes.
/// </summary>
internal sealed class MicInput : IDisposable
{
    private const int Size = Clip.Rate, Target = 1400;
    private readonly float[] _ring = new float[Size * 2];
    private readonly object _gate = new();
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private long _written;
    private double _read, _smooth;
    private bool _primed;
    private List<short>? _recording;

    public string? DeviceId { get; private set; }
    public bool Running { get; private set; }
    public float Level { get; private set; }
    public event Action? Failed;

    public void Start(string? deviceId)
    {
        if (Running && deviceId == DeviceId) return;
        Stop();
        DeviceId = deviceId;
        if (deviceId == null) return;
        try
        {
            using var en = new MMDeviceEnumerator();
            _device = en.GetDevice(deviceId);
            var capture = new WasapiCapture(_device, true, 20) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2) };
            capture.DataAvailable += (_, e) => Write(e.Buffer, e.BytesRecorded);
            capture.RecordingStopped += (_, e) =>
            {
                if (capture != _capture) return;
                Log.Warn($"Microphone stopped: {e.Exception?.Message ?? "no reason given"}");
                Running = false;
                Failed?.Invoke();
            };
            _capture = capture;
            capture.StartRecording();
            Running = true;
            Log.Info("Microphone running");
        }
        catch (Exception ex)
        {
            Log.Warn($"The microphone couldn't start: {ex.Message}");
            Stop();
        }
    }

    public void Stop()
    {
        Running = false;
        var capture = _capture;
        _capture = null;
        try { capture?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }
        _device = null;
        _primed = false;
        Level = 0;
    }

    private void Write(byte[] bytes, int count)
    {
        AudioThread.Raise();
        float peak = 0;
        lock (_gate)
        {
            for (int i = 0; i + 8 <= count; i += 8)
            {
                float l = BitConverter.ToSingle(bytes, i), r = BitConverter.ToSingle(bytes, i + 4);
                int at = (int)(_written++ % Size) * 2;
                _ring[at] = l;
                _ring[at + 1] = r;
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                if (_recording != null && _recording.Count < Clip.Rate * 2 * 120)
                {
                    _recording.Add(Decoder.ToShort(l));
                    _recording.Add(Decoder.ToShort(r));
                }
            }
        }
        Level = Math.Max(peak, Level * 0.8f);
    }

    /// <summary>Adds the microphone to the buffer.</summary>
    public void Mix(float[] buffer, int offset, int frames, float gain)
    {
        lock (_gate)
        {
            double waiting = _written - _read;
            if (!_primed || waiting > Size / 4)
            {
                if (_written < Target) return;
                _read = _written - Target;
                _smooth = waiting = Target;
                _primed = Running;
                if (!_primed) return;
            }
            _smooth += (waiting - _smooth) * 0.02;
            double step = 1 + Math.Clamp((_smooth - Target) / Target * 0.01, -0.005, 0.005);
            for (int i = 0; i < frames; i++)
            {
                long at = (long)_read;
                if (at + 2 >= _written)
                {
                    _primed = false; // ran dry: wait until there is a cushion again
                    return;
                }
                float t = (float)(_read - at);
                for (int c = 0; c < 2; c++)
                    buffer[offset + i * 2 + c] += gain * VoicePlayer.Cubic(At(at - 1, c), At(at, c), At(at + 1, c), At(at + 2, c), t);
                _read += step;
            }
        }
    }

    private float At(long frame, int channel) => _ring[(int)(Math.Max(0, frame) % Size) * 2 + channel];

    public void BeginRecording()
    {
        lock (_gate) _recording = new List<short>(Clip.Rate * 20);
    }

    public short[] EndRecording()
    {
        lock (_gate)
        {
            var data = _recording?.ToArray() ?? Array.Empty<short>();
            _recording = null;
            return data;
        }
    }

    public void Dispose() => Stop();
}
