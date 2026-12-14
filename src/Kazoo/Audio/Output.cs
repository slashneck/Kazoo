using System.Runtime.InteropServices;
using Kazoo.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Kazoo.Audio;

/// <summary>
/// Plays a mix on one device. NAudio has the same, but not with the two things a call needs: staying out of recordings of
/// the PC's sound, and staying at full volume while Windows turns other programs down.
/// </summary>
internal sealed class Output : IDisposable
{
    // Windows leaves a stream with this flag out of everything that records the PC's sound, like a stream share in Discord.
    // Otherwise viewers hear your voice twice: from your mic, and from the cable it runs through.
    private const uint PreventLoopbackCapture = 0x01000000;
    private const int BufferMs = 40;

    private readonly string _deviceId;
    private readonly ISampleProvider _source;
    private readonly bool _hidden, _cable;
    private readonly AutoResetEvent _ready = new(false);
    private readonly ManualResetEventSlim _started = new(false);
    private Exception? _problem;
    private readonly Thread _thread;
    private volatile bool _stop;

    /// <summary>The device went away or refused to go on.</summary>
    public event Action<Exception>? Failed;

    /// <param name="cable">Nobody but Kazoo should turn this one down or mute it.</param>
    public Output(string deviceId, ISampleProvider source, bool hidden, bool cable)
    {
        _deviceId = deviceId;
        _source = source;
        _hidden = hidden;
        _cable = cable;
        _thread = new Thread(Run) { IsBackground = true, Name = "output" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    private AudioClient Open(MMDevice device)
    {
        var client = device.AudioClient;
        try
        {
            Initialize(client, _hidden ? PreventLoopbackCapture : 0);
            return client;
        }
        catch (COMException ex) when (_hidden)
        {
            Log.Warn($"This Windows can't keep the sound out of recordings: 0x{ex.HResult:X8}");
            client.Dispose();
            client = device.AudioClient; // a failed one can't be used again
            Initialize(client, 0);
            return client;
        }
    }

    private void Initialize(AudioClient client, uint extra) => client.Initialize(AudioClientShareMode.Shared,
        (AudioClientStreamFlags)(extra | ProcessLoopback.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | Wasapi.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | Wasapi.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY),
        BufferMs * 10_000L, 0, _source.WaveFormat, Guid.Empty);

    /// <summary>Returns once the device plays, or throws when it doesn't want to.</summary>
    public void Play()
    {
        _thread.Start();
        if (!_started.Wait(5000)) throw new TimeoutException("The device doesn't answer");
        if (_problem != null) throw _problem;
    }

    private void Run()
    {
        try
        {
            // Everything stays on this thread: Windows doesn't let one borrow the device objects of another
            AudioThread.Raise();
            using var en = new MMDeviceEnumerator();
            using var device = en.GetDevice(_deviceId);
            using var client = Open(device);
            client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle());
            try { Ducking.OptOut(_deviceId); }
            catch (Exception ex) { Log.Warn($"Windows may turn the sound down in calls: {ex.Message}"); }
            int size = client.BufferSize, channels = _source.WaveFormat.Channels;
            var buffer = new float[size * channels];
            var render = client.AudioRenderClient;
            long check = 0;
            Fill(size);
            client.Start();
            _started.Set();
            while (!_stop)
            {
                _ready.WaitOne(200);
                if (_stop) break;
                int free = size - client.CurrentPadding;
                if (free > 0) Fill(free);
                if (_cable && Environment.TickCount64 >= check)
                {
                    KeepOpen(device);
                    check = Environment.TickCount64 + 1000;
                }
            }
            client.Stop();

            void Fill(int frames)
            {
                _source.Read(buffer, 0, frames * channels);
                Marshal.Copy(buffer, 0, render.GetBuffer(frames), frames * channels);
                render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
            }
        }
        catch (Exception ex)
        {
            if (!_started.IsSet)
            {
                _problem = ex;
                _started.Set();
            }
            else if (!_stop) Failed?.Invoke(ex);
        }
    }

    /// <summary>Muting Kazoo in the Windows mixer is meant for your headphones, but it would silence your voice in the call too.</summary>
    private static void KeepOpen(MMDevice device)
    {
        try
        {
            var volume = device.AudioSessionManager.SimpleAudioVolume;
            if (!volume.Mute && volume.Volume > 0.99f) return;
            volume.Mute = false;
            volume.Volume = 1;
            Log.Info("Windows had Kazoo turned down or muted on the cable, it's open again");
        }
        catch (COMException) { } // the device is just going away
    }

    public void Dispose()
    {
        _stop = true;
        _ready.Set();
        if (_thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(1000);
    }
}
