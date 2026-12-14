using Kazoo.Core;
using Kazoo.Platform;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Kazoo.Audio;

public sealed record VoiceState(string Pad, int Id, double Progress, double PerSecond, float Level, bool OnlyMe, int Take);

/// <summary>
/// Plays pads into two places at once: your headphones, and a virtual cable together with your microphone, which is what
/// Discord hears. Each has its own volume.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    /// <summary>KAZOO_SILENT mixes without opening any sound card. Only in isolated test runs.</summary>
    internal static readonly bool Silent = AppPaths.IsIsolatedTestRun && Environment.GetEnvironmentVariable("KAZOO_SILENT") == "1";
    private const int TalkKeyLead = Clip.Rate * 80 / 1000; // Discord needs a moment to open the mic after the key goes down

    private sealed class Voice
    {
        public required int Id;
        public required string Pad;
        public required int Take;
        public required double Seconds;
        public required bool OnlyMe;
        public VoicePlayer? Hear, Send;
    }

    private readonly Func<Settings> _settings;
    private readonly MicSwitch _micSwitch;
    private readonly Bus _hear = new("Headphones"), _send = new("Cable");
    private readonly MicInput _mic = new();
    private readonly CatchBuffer _catch = new();
    private readonly DeviceWatcher _watcher;
    private readonly System.Threading.Timer _micCheck;
    private readonly object _gate = new(), _configure = new();
    private readonly List<Voice> _voices = new();
    private readonly Dictionary<string, int> _lastTake = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Clip> _own = new();
    private string _twist = "";
    private int _nextId;
    private float _duck = 1;
    private int _micWanted;
    private bool _disposed;

    /// <summary>Raised on a worker thread after devices were opened, closed or changed.</summary>
    public event Action? DevicesChanged;
    /// <summary>A sound is about to go out to the others.</summary>
    public event Action? Sending;

    public CableInfo? Cable { get; private set; }
    public string? HeadphonesId => _hear.DeviceId;
    public string? MicId { get; private set; }
    public bool CableRunning => _send.Running;
    public bool HeadphonesRunning => _hear.Running;
    internal int MicGaps => _mic.Gaps;
    public bool CatchRunning => _catch.Running;
    public string? CatchProblem => _catch.Problem;
    public string Twist => _twist;

    public AudioEngine(Func<Settings> settings)
    {
        _settings = settings;
        _micSwitch = new MicSwitch(settings);
        _send.Extra = MixMic;
        _send.SoundGain = Duck;
        _hear.Failed += RetrySoon;
        _send.Failed += RetrySoon;
        _mic.Failed += RetrySoon;
        _watcher = new DeviceWatcher(Configure);
        _micCheck = new System.Threading.Timer(_ => { if (_send.Running && !_disposed) _micSwitch.Apply(Cable?.MicId); }, null, 5000, 5000);
        try { MediaFoundationApi.Startup(); } catch (Exception ex) { Log.Warn($"Media Foundation: {ex.Message}"); }
    }

    /// <summary>For good: Kazoo is about to go away.</summary>
    public void RestoreMic() => _micSwitch.Restore();

    private void RetrySoon() => Task.Delay(800).ContinueWith(_ => Configure());

    /// <summary>Opens what the settings ask for. Devices that are already right keep playing.</summary>
    public void Configure()
    {
        lock (_configure)
        {
            if (_disposed) return;
            var s = _settings();
            ApplyLevels();
            try
            {
                string? headphones = Devices.Resolve(DataFlow.Render, s.HeadphonesId);
                Cable = Devices.Cable(s.CableId);
                bool cable = Cable != null && Cable.Id != headphones;
                // The others get your sounds through the mic already. From your headphones they'd hear them a second time.
                _hear.Start(headphones, hidden: cable);
                _send.Start(cable ? Cable!.Id : null, hidden: true, cable: true);
                if (cable && s.OwnsCable) MicSwitch.KeepOffSpeakers(Cable!.Id, headphones);
                _micSwitch.Apply(_send.Running ? Cable?.MicId : null);
                MicId = Devices.Resolve(DataFlow.Capture, s.MicId.Length > 0 ? s.MicId : _micSwitch.RealMic ?? "");
                _mic.Start((_send.Running && s.SendMic || Volatile.Read(ref _micWanted) > 0) && !Silent ? MicId : null);
                _catch.Configure(s.CatchEnabled, s.CatchSource);
            }
            catch (Exception ex) { Log.Error("Opening the audio devices failed", ex); }
        }
        DevicesChanged?.Invoke();
    }

    public void ApplyLevels()
    {
        var s = _settings();
        _hear.Volume = (float)Math.Clamp(s.HearVolume, 0, 1);
        _send.Volume = (float)s.SendGain;
        lock (_gate)
        {
            foreach (var v in _voices)
            {
                if (v.Hear != null) v.Hear.Muted = !s.HearOn && !v.OnlyMe;
                if (v.Send != null) v.Send.Muted = !s.SendOn;
            }
        }
    }

    private void MixMic(float[] buffer, int offset, int frames)
    {
        if (_settings().SendMic) _mic.Mix(buffer, offset, frames, (float)Math.Clamp(_settings().MicVolume, 0, 3));
    }

    private float Duck(int frames)
    {
        bool talking = _settings().DuckWhileTalking && _mic.Level > 0.04f;
        float target = talking ? 0.3f : 1f, seconds = talking ? 0.04f : 0.5f;
        return _duck += (target - _duck) * Math.Min(1, frames / (Clip.Rate * seconds));
    }

    // ---------- playing ----------

    /// <summary>A pad was pressed. What that means depends on the pad's mode.</summary>
    /// <param name="once">Plays it through a single time whatever the mode, for listening to it in the editor.</param>
    /// <returns>False when the press stopped the pad instead of playing it.</returns>
    public bool Press(Pad pad, bool onlyMe = false, bool once = false)
    {
        if (!once && pad.Mode is "toggle" or "loop" && IsPlaying(pad.Id))
        {
            StopPad(pad.Id);
            return false;
        }
        if (once || pad.Mode != "layer") StopPad(pad.Id);

        int index = NextTake(pad);
        var take = pad.Takes[index];
        var clip = ClipCache.Get(take.File);
        int start = Math.Clamp((int)(take.Start * Clip.Rate), 0, Math.Max(0, clip.Frames - 1));
        int end = Math.Clamp((int)(take.End * Clip.Rate), start + 1, Math.Max(start + 1, clip.Frames));
        double gain = pad.Volume * (pad.Level ? Math.Pow(10, take.LevelDb / 20) : 1);
        Play(pad.Id, index, new PlaySpec(clip, start, end, (float)gain, pad.Speed, pad.FadeIn, pad.FadeOut, pad.Mode == "loop" && !once), onlyMe);
        return true;
    }

    /// <summary>Plays a sound from Discover for you alone, also while the rest of it is still arriving.</summary>
    public void Listen(string name, IncomingSound sound, double seconds)
    {
        Stop(v => v.Pad.StartsWith("find:", StringComparison.Ordinal), 0.03);
        var (start, levelDb) = sound.Opening();
        int end = Math.Clamp((int)(seconds * Clip.Rate), start + 1, sound.Clip.Frames);
        Play(name, 0, new PlaySpec(sound.Clip, start, end, (float)Math.Pow(10, levelDb / 20), 1, 0, 0, false), onlyMe: true);
    }

    /// <summary>One of Kazoo's own sounds, for you alone. Pressing again starts it over.</summary>
    public void PlayOwn(string name, string path)
    {
        StopPad(name);
        var clip = _own.GetOrAdd(path, Decoder.Decode);
        double gain = Math.Pow(10, Loudness.LevelingGain(clip, 0, clip.Frames) / 20);
        Play(name, 0, new PlaySpec(clip, 0, clip.Frames, (float)gain, 1, 0, 0, false), onlyMe: true);
    }

    public void Release(Pad pad)
    {
        if (pad.Mode == "hold") StopPad(pad.Id);
    }

    private void Play(string padId, int take, PlaySpec spec, bool onlyMe)
    {
        var voice = new Voice { Id = Interlocked.Increment(ref _nextId), Pad = padId, Take = take, Seconds = (double)(spec.End - spec.Start) / Clip.Rate, OnlyMe = onlyMe };
        bool send = _send.Running && !onlyMe;
        var s = _settings();
        if (send && s.SendOn) Sending?.Invoke();
        if (_hear.Running) voice.Hear = new VoicePlayer(spec, _twist, 0) { Muted = !s.HearOn && !onlyMe };
        if (send) voice.Send = new VoicePlayer(spec, _twist, s.PushToTalk is { Key: > 0 } ? TalkKeyLead : 0) { Muted = !s.SendOn };
        if (voice.Hear == null && voice.Send == null) throw new InvalidOperationException("There is no playback device to play on");
        lock (_gate) _voices.Add(voice);
        if (voice.Hear != null) _hear.Add(voice.Hear);
        if (voice.Send != null) _send.Add(voice.Send);
    }

    /// <summary>Random, but never the same one twice in a row.</summary>
    private int NextTake(Pad pad)
    {
        int count = pad.Takes.Count;
        if (count == 0) throw new InvalidOperationException("This pad has no sound");
        int pick = 0;
        if (count > 1)
        {
            lock (_gate)
            {
                int last = _lastTake.GetValueOrDefault(pad.Id, -1);
                do pick = Random.Shared.Next(count); while (pick == last);
                _lastTake[pad.Id] = pick;
            }
        }
        return pick;
    }

    private void Prune() => _voices.RemoveAll(v => (v.Hear == null || !_hear.Has(v.Hear)) && (v.Send == null || !_send.Has(v.Send)));

    public bool IsPlaying(string padId)
    {
        lock (_gate)
        {
            Prune();
            return _voices.Any(v => v.Pad == padId);
        }
    }

    public bool IsSending
    {
        get
        {
            lock (_gate) return _settings().SendOn && _voices.Any(v => v.Send != null && _send.Has(v.Send));
        }
    }

    public void StopPad(string padId) => Stop(v => v.Pad == padId, 0.03);
    public void StopAll() => Stop(_ => true, 0.12);

    private void Stop(Func<Voice, bool> which, double seconds)
    {
        lock (_gate)
        {
            foreach (var v in _voices.Where(which))
            {
                if (v.Hear != null) _hear.Stop(v.Hear, seconds);
                if (v.Send != null) _send.Stop(v.Send, seconds);
            }
            _voices.RemoveAll(v => which(v)); // the fade out still plays, but the pad is free again
        }
    }

    public void SetTwist(string twist)
    {
        _twist = VoicePlayer.Twists.Contains(twist) ? twist : "";
        _hear.SetTwist(_twist);
        _send.SetTwist(_twist);
    }

    /// <summary>Everything the window draws each frame.</summary>
    public (List<VoiceState> Voices, float Mic, float Send, float Hear, float Catch) Frame()
    {
        lock (_gate)
        {
            Prune();
            var voices = _voices.Select(v =>
            {
                var p = v.Hear != null && _hear.Has(v.Hear) ? v.Hear : v.Send!;
                return new VoiceState(v.Pad, v.Id, Math.Round(p.Progress, 4), Math.Round(p.Rate / Math.Max(0.01, v.Seconds), 4), p.Level, v.OnlyMe, v.Take);
            }).ToList();
            return (voices, _mic.Level, _send.Level, _hear.Level, _catch.Level);
        }
    }

    // ---------- microphone, catching, checking ----------

    /// <summary>Keeps the microphone open for a level meter or a recording, also without a cable.</summary>
    public void WantMic(bool on)
    {
        if (on) Interlocked.Increment(ref _micWanted);
        else Interlocked.Decrement(ref _micWanted);
        Configure();
    }

    public void BeginRecording()
    {
        WantMic(true);
        if (!_mic.Running)
        {
            WantMic(false);
            throw new InvalidOperationException("The microphone couldn't be opened. Check that Windows lets apps use it.");
        }
        _mic.BeginRecording();
    }

    /// <summary>Returns the new file in the sounds folder, or null when nothing was recorded.</summary>
    public string? EndRecording(bool keep)
    {
        var data = _mic.EndRecording();
        WantMic(false);
        return keep && data.Length > Clip.Rate / 5 ? SaveClip(data) : null;
    }

    public string? Catch(int seconds)
    {
        var data = _catch.Take(seconds);
        return data.Length == 0 ? null : SaveClip(data);
    }

    private static string SaveClip(short[] data)
    {
        string file = Library.NewId() + ".wav";
        Decoder.SaveWav(Path.Combine(AppPaths.SoundsDir, file), data);
        return file;
    }

    /// <summary>Records what comes out of the cable and plays it back to you: exactly what the others hear.</summary>
    public async Task<bool> HearYourself(int seconds)
    {
        if (Cable is not { MicId.Length: > 0 } cable) throw new InvalidOperationException("The virtual mic isn't connected");
        var data = new List<short>();
        await Task.Run(async () =>
        {
            using var en = new MMDeviceEnumerator();
            using var device = en.GetDevice(cable.MicId);
            using var capture = new WasapiCapture(device, true, 50) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2) };
            capture.DataAvailable += (_, e) =>
            {
                lock (data)
                    for (int i = 0; i + 4 <= e.BytesRecorded; i += 4) data.Add(Decoder.ToShort(BitConverter.ToSingle(e.Buffer, i)));
            };
            capture.StartRecording();
            await Task.Delay(seconds * 1000);
            capture.StopRecording();
        });
        short[] heard;
        lock (data) heard = data.ToArray();
        if (heard.Length < 2 || heard.All(v => Math.Abs((int)v) < 60)) return false;
        var clip = new Clip { Data = heard };
        Play("", 0, new PlaySpec(clip, 0, clip.Frames, 1, 1, 0, 0, false), onlyMe: true);
        return true;
    }

    // ---------- export ----------

    public const double DiscordSeconds = 5.2;

    /// <summary>Saves a pad as an MP3 that fits Discord's own soundboard: at most 5.2 seconds and 512 KB.</summary>
    public static void SaveForDiscord(Pad pad, string path)
    {
        var take = pad.Takes[0];
        var clip = ClipCache.Get(take.File);
        int start = (int)(take.Start * Clip.Rate), end = Math.Min(clip.Frames, (int)(take.End * Clip.Rate));
        int longest = (int)((DiscordSeconds - 0.1) * Clip.Rate * pad.Speed); // encoders pad the end a little
        bool cut = end - start > longest;
        if (cut) end = start + longest;
        double gain = pad.Volume * (pad.Level ? Math.Pow(10, take.LevelDb / 20) : 1);
        var player = new VoicePlayer(new PlaySpec(clip, start, end, (float)gain, pad.Speed, pad.FadeIn, cut ? Math.Max(0.25, pad.FadeOut) : pad.FadeOut, false), "", 0);
        var limiter = new Limiter();
        var data = new List<byte>();
        var buffer = new float[960];
        while (!player.Finished)
        {
            Array.Clear(buffer);
            player.Mix(buffer, 0, buffer.Length / 2);
            limiter.Run(buffer, 0, buffer.Length);
            foreach (float v in buffer) data.AddRange(BitConverter.GetBytes(Decoder.ToShort(v)));
        }
        using var source = new RawSourceWaveStream(new MemoryStream(data.ToArray()), new WaveFormat(Clip.Rate, 16, 2));
        MediaFoundationEncoder.EncodeToMp3(source, path, 192000);
        if (new FileInfo(path).Length > 512 * 1024) throw new InvalidOperationException("The file came out bigger than Discord allows");
    }

    public void Dispose()
    {
        lock (_configure) _disposed = true;
        _watcher.Dispose();
        _micCheck.Dispose();
        _micSwitch.Restore();
        _catch.Dispose();
        _mic.Dispose();
        _send.Dispose();
        _hear.Dispose();
    }
}
