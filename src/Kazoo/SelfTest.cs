#if DEBUG
using Kazoo.Audio;
using Kazoo.Core;
using NAudio.Wave;

namespace Kazoo;

/// <summary>Headless checks used during development. The results go to a text file.</summary>
internal static class SelfTest
{
    private static readonly List<string> Out = new();
    private static int _failed;

    private static void Check(string what, bool ok, string detail = "")
    {
        Out.Add($"{(ok ? "ok  " : "FAIL")} {what} {detail}");
        if (!ok) _failed++;
    }

    public static int Run(string report)
    {
        try { All(); }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Opens the cable a few times like a start of Kazoo does, sends a quiet tone and shows how far it gets. Short and light.</summary>
    public static int Call(string report, int rounds)
    {
        try
        {
            var cable = Audio.Devices.OwnCable()!;
            string file = Library.NewId() + ".wav";
            Decoder.SaveWav(Path.Combine(AppPaths.SoundsDir, file), Tone(997, 6, 0.2).Data);
            var pad = new Pad { Level = false, Takes = { Library.Measure(file, false) } };
            for (int round = 1; round <= rounds; round++)
            {
                var settings = new Settings { CableId = cable.Id, HearOn = false, HearVolume = 0, SendVolume = 1, MicVolume = 0 };
                using var engine = new AudioEngine(() => settings);
                engine.Configure();
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                using var feed = en.GetDevice(cable.Id);
                using var mic = en.GetDevice(cable.MicId);
                var heard = new List<float>(Clip.Rate * 8);
                using var capture = new NAudio.CoreAudioApi.WasapiCapture(mic, true, 100) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2) };
                capture.DataAvailable += (_, e) => { for (int i = 0; i + 8 <= e.BytesRecorded; i += 8) heard.Add(BitConverter.ToSingle(e.Buffer, i)); };
                capture.StartRecording();
                Thread.Sleep(500);
                engine.Press(pad);
                Thread.Sleep(3000);
                float feedPeak = feed.AudioMeterInformation.MasterPeakValue, micPeak = mic.AudioMeterInformation.MasterPeakValue;
                string sessions = "";
                var list = feed.AudioSessionManager.Sessions;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].GetProcessID == Environment.ProcessId) sessions += $" [{list[i].State.ToString()[17..]} volume {list[i].SimpleAudioVolume.Volume:0.00} muted {list[i].SimpleAudioVolume.Mute} peak {list[i].AudioMeterInformation.MasterPeakValue:0.000}]";
                capture.StopRecording();
                var late = heard.Skip(Clip.Rate * 2).ToArray();
                int gaps = 0;
                for (int i = 1; i < late.Length; i++) if (Math.Abs(late[i] - late[i - 1]) > 0.029 * Settings.LoudestForOthers || late[i] == 0 && late[i - 1] == 0) gaps++;
                float got = late.Select(Math.Abs).DefaultIfEmpty().Max();
                double want = 0.2 * Settings.LoudestForOthers;
                Check($"round {round}", Math.Abs(got / want - 1) < 0.05 && gaps == 0, $"mixed {engine.Frame().Send:0.000}, program {sessions}, feed {feedPeak:0.000}, mic {micPeak:0.000}, recorded {got:0.000}, {gaps} bad samples");
            }
        }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>The volume knob after an update, and the default mic when another program changes it. Plays nothing.</summary>
    public static int Switch(string report)
    {
        foreach (var (old, factor) in new[] { (0.12, 0.12), (0.3, 0.3), (0.8, 0.126), (1, 0.35), (0, 0) })
        {
            File.WriteAllText(Path.Combine(AppPaths.DataDir, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { sendVolume = old }, Settings.Json));
            var s = Settings.Load();
            Check($"old volume {old * 100:0}", Math.Abs(s.SendGain - factor) < 0.004, $"knob at {s.SendVolume * 100:0}, factor {s.SendGain:0.000}");
            s.Save();
            Check("and only once", Math.Abs(Settings.Load().SendVolume - s.SendVolume) < 0.001);
        }
        const NAudio.CoreAudioApi.DataFlow mics = NAudio.CoreAudioApi.DataFlow.Capture;
        var before = Platform.DefaultDevices.Get(mics);
        string cable = Audio.Devices.OwnCable()!.MicId;
        var settings = new Settings();
        var mic = new Platform.MicSwitch(() => settings);
        bool Taken() => Platform.DefaultDevices.Get(mics).All(id => id == cable);
        try
        {
            mic.Apply(cable);
            Check("takes the default", Taken());
            Platform.DefaultDevices.Set(before);
            mic.Apply(cable);
            Check("takes it back", Taken());
            Check("still knows the real mic", settings.RealMics?.SequenceEqual(before) == true);
            for (int i = 0; i < 6; i++)
            {
                Platform.DefaultDevices.Set(before);
                mic.Apply(cable);
            }
            Check("gives up when something insists", !Taken());
        }
        finally
        {
            mic.Restore();
            Platform.DefaultDevices.Set(before);
        }
        mic.Apply(cable);
        Check("stays away after closing", before.SequenceEqual(Platform.DefaultDevices.Get(mics)));
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Mixes every sound of a library without a sound card and compares the result with the sound itself.</summary>
    public static int Quality(string report, string folder)
    {
        foreach (string path in Directory.GetFiles(folder))
        {
            var clip = Decoder.Decode(path);
            var bus = new Bus("test") { Volume = 0.8f };
            float gain = (float)Math.Pow(10, Loudness.LevelingGain(clip, 0, clip.Frames) / 20);
            bus.Add(new VoicePlayer(new PlaySpec(clip, 0, clip.Frames, gain, 1, 0, 0, false), "", 0));
            var buffer = new float[960];
            double signal = 0, error = 0;
            int limited = 0;
            for (int at = 0; at + 480 < clip.Frames - 2000; at += 480)
            {
                bus.Read(buffer, 0, 960);
                for (int i = 0; i < 960; i++)
                {
                    double want = clip.Data[at * 2 + i] / 32768.0 * gain * 0.8;
                    if (Math.Abs(want) > 0.95) limited++;
                    signal += want * want;
                    error += (want - buffer[i]) * (want - buffer[i]);
                }
            }
            double db = 10 * Math.Log10(signal / Math.Max(1e-20, error));
            Check(Path.GetFileName(path), db > 60 || limited > 0, $"{clip.Frames / (double)Clip.Rate:0.0} s, difference {(db > 150 ? "none" : $"{-db:0} dB")}, {limited} samples at the limit");
        }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Decodes every file in a folder. They are expected to hold a 1000 Hz tone.</summary>
    public static int Files(string report, string folder)
    {
        foreach (string path in Directory.GetFiles(folder))
        {
            try
            {
                var clip = Decoder.Decode(path);
                Check(Path.GetFileName(path), clip.Data.Length > Clip.Rate && Share(clip.Data, 1000) > 0.1, $"{clip.Data.Length / 2.0 / Clip.Rate:0.000} s, {Share(clip.Data, 1000):0.000}");
            }
            catch (Exception ex) { Check(Path.GetFileName(path), false, ex.Message); }
            if (!path.EndsWith(".mp3")) continue;

            // the same file the way Discover plays it, in small pieces
            var whole = Decoder.Decode(path);
            var sound = new IncomingSound(3, Path.Combine(AppPaths.LocalDataDir, "incoming.mp3"),
                _ => Task.FromResult(new HttpResponseMessage { Content = new StreamContent(File.OpenRead(path)) }), _ => { });
            sound.File.GetAwaiter().GetResult();
            var data = sound.Clip.Data.Skip(Clip.Rate / 5 * 2).Take(Clip.Rate * 5).ToArray();
            int jump = 0, allowed = 0; // a click is a bigger step than the tone ever makes
            for (int i = 2; i < data.Length; i++) jump = Math.Max(jump, Math.Abs(data[i] - data[i - 2]));
            for (int i = Clip.Rate; i < Clip.Rate * 4; i++) allowed = Math.Max(allowed, Math.Abs(whole.Data[i] - whole.Data[i - 2]));
            Check("  while it downloads", Math.Abs(Share(data, 1000) - Share(whole.Data.Skip(Clip.Rate).Take(Clip.Rate * 3).ToArray(), 1000)) < 0.01 && jump < allowed * 1.1,
                $"{Share(data, 1000):0.000}, biggest step {jump} of {allowed}");
        }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Takes the cable off this PC, like uninstalling does.</summary>
    public static int RemoveCable(string report)
    {
        try
        {
            var speakers = Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Render);
            var mics = Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture);
            Check("the cable is recognized without settings", Platform.CableSetup.IsOurs(new Settings()));
            string outcome = Platform.CableSetup.Remove();
            Check("removed", outcome == "removed", outcome);
            Check("no cable left", Audio.Devices.OwnCable() == null);
            Check("default devices are as before", speakers.SequenceEqual(Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Render)) &&
                                                   mics.SequenceEqual(Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture)));
        }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Installs the cable if asked to, sends a tone through it, and switches the Windows default mic there and back.</summary>
    public static int Cable(string report, bool install)
    {
        try
        {
            var speakers = Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Render);
            var mics = Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture);
            if (install) Out.Add("     install: " + Platform.CableSetup.Install(step => Out.Add("     " + step)).GetAwaiter().GetResult());
            Out.Add("     playback: " + string.Join(", ", Audio.Devices.List(NAudio.CoreAudioApi.DataFlow.Render).Select(d => d.Name)));
            Out.Add("     mics: " + string.Join(", ", Audio.Devices.List(NAudio.CoreAudioApi.DataFlow.Capture).Select(d => d.Name)));
            Check("default devices are as before", speakers.SequenceEqual(Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Render)) &&
                                                   mics.SequenceEqual(Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture)));
            var cable = Audio.Devices.Cables().FirstOrDefault();
            Check("cable found", cable != null, $"{cable?.Name} to {cable?.MicName}");
            if (cable != null)
            {
                var settings = new Settings { CableId = cable.Id, HearOn = false, HearVolume = 0, SendVolume = 1 };
                using (var engine = new AudioEngine(() => settings))
                {
                    engine.Configure();
                    Thread.Sleep(800);
                    var now = Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture);
                    Check("the virtual mic is the default", now.All(id => id == cable.MicId));
                    Check("the real mic still feeds it", engine.MicId == mics[0], engine.MicId ?? "none");
                    var heard = new List<short>();
                    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    using var device = en.GetDevice(cable.MicId);
                    using var capture = new NAudio.CoreAudioApi.WasapiCapture(device, true, 20) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2) };
                    capture.DataAvailable += (_, e) => { for (int i = 0; i + 4 <= e.BytesRecorded; i += 4) heard.Add(Decoder.ToShort(BitConverter.ToSingle(e.Buffer, i))); };
                    capture.StartRecording();
                    Thread.Sleep(1500);
                    float micPeak = engine.Frame().Mic;
                    var quiet = heard.ToArray();
                    string file = Library.NewId() + ".wav";
                    Decoder.SaveWav(Path.Combine(AppPaths.SoundsDir, file), Tone(1000, 3, 0.2).Data);
                    engine.Press(new Pad { Level = false, Takes = { Library.Measure(file, false) } });
                    Thread.Sleep(2500);
                    capture.StopRecording();
                    var loud = heard.Skip(heard.Count - Clip.Rate * 2).ToArray();
                    Check("the sound comes out of the virtual mic", Share(loud, 1000) is > 0.06 and < 0.08, $"{Share(loud, 1000):0.000}, sent 0.070");
                    Check("and so does the real mic", quiet.Skip(Clip.Rate).Any(v => v != 0), $"mic peak {micPeak:0.0000}, in the cable {quiet.Skip(Clip.Rate).Select(v => Math.Abs((int)v)).DefaultIfEmpty().Max() / 32768.0:0.0000}");
                }
                Check("the real mic is the default again", mics.SequenceEqual(Platform.DefaultDevices.Get(NAudio.CoreAudioApi.DataFlow.Capture)));
            }
        }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>Real sound cards: a tone and the microphone into a muted output, read back through its loopback.</summary>
    public static int Devices(string report, string outputName)
    {
        try
        {
            var output = Audio.Devices.List(NAudio.CoreAudioApi.DataFlow.Render).First(d => d.Name.Contains(outputName));
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var device = en.GetDevice(output.Id);
            if (!device.AudioEndpointVolume.Mute) throw new InvalidOperationException("That output isn't muted");
            using var mic = new MicInput();
            mic.Start(Audio.Devices.Resolve(NAudio.CoreAudioApi.DataFlow.Capture, ""));
            using var bus = new Bus("Test");
            var sizes = new HashSet<int>();
            int mixes = 0, empty = 0;
            long longest = 0, last = 0;
            float micPeak = 0;
            bus.Extra = (buffer, offset, frames) =>
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (last > 0 && mixes > 50) longest = Math.Max(longest, now - last);
                last = now;
                var alone = new float[frames * 2];
                mic.Mix(alone, 0, frames, 1);
                mixes++;
                sizes.Add(frames);
                if (mixes > 50 && alone.All(v => v == 0)) empty++;
                micPeak = Math.Max(micPeak, alone.Max(Math.Abs));
            };
            var heard = new List<float>();
            using var loopback = new WasapiLoopbackCapture(device);
            loopback.DataAvailable += (_, e) => { for (int i = 0; i + 4 <= e.BytesRecorded; i += 8) heard.Add(BitConverter.ToSingle(e.Buffer, i)); };
            bus.Start(output.Id, hidden: false);
            loopback.StartRecording();
            Thread.Sleep(1000);
            var tone = Tone(440, 15, 0.25);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int before = heard.Count;
            bus.Add(new VoicePlayer(new PlaySpec(tone, 0, tone.Frames, 1, 1, 0, 0, false), "", 0));
            while (heard.Count <= before || heard[^1] == 0 && clock.ElapsedMilliseconds < 2000) Thread.Sleep(1);
            Check("from press to output", clock.ElapsedMilliseconds < 120, $"{clock.ElapsedMilliseconds} ms including the way back in");
            Thread.Sleep(13500);
            loopback.StopRecording();
            var middle = heard.Skip(before + Clip.Rate * 2).Take(Clip.Rate * 10).ToArray();
            double jump = 0;
            for (int i = 1; i < middle.Length; i++) jump = Math.Max(jump, Math.Abs(middle[i] - middle[i - 1]));
            var clicks = Enumerable.Range(1, middle.Length - 1).Where(i => Math.Abs(middle[i] - middle[i - 1]) > 0.06).ToList();
            Check("ten seconds without a dropout", middle.Length == Clip.Rate * 10 && clicks.Count == 0, $"{clicks.Count} clicks, biggest step {jump:0.0000}, at {string.Join(' ', clicks.Take(8).Select(i => $"{i / (double)Clip.Rate:0.000}"))}");
            if (clicks.Count > 0)
            {
                Out.Add("     " + string.Join(' ', middle.Skip(clicks[0] - 4).Take(12).Select(v => v.ToString("0.000"))));
                Out.Add("     gaps " + string.Join(',', clicks.Zip(clicks.Skip(1), (a, b) => b - a).Take(16)) + $" sizes {string.Join(',', sizes)}");
            }
            Check("microphone runs along", mic.Running && mixes > 500, $"{mixes} blocks, {empty} without mic, peak {micPeak:0.000}");
            Check("the microphone never ran dry", empty == 0);
            Out.Add($"     longest wait between two blocks: {longest * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms");

            using var catcher = new CatchBuffer();
            catcher.Configure(true, "all");
            Thread.Sleep(2500);
            Check("catch listens", catcher.Running, catcher.Problem ?? "");
            bus.Add(new VoicePlayer(new PlaySpec(tone, 0, Clip.Rate * 2, 1, 1, 0, 0, false), "", 0));
            Thread.Sleep(2500);
            Out.Add($"     Kazoo's own tone in the catch: {Share(catcher.Take(2), 440):0.00000}");
            File.WriteAllText(report + ".ready", "");
            Thread.Sleep(6000); // the test script plays 1000 Hz from another program now
            var caught = catcher.Take(4);
            Check("another program is caught", Share(caught, 1000) > 0.01 && Share(caught, 440) < 0.005, $"1000 Hz {Share(caught, 1000):0.0000}, 440 Hz {Share(caught, 440):0.00000}");
        }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        File.WriteAllLines(report, Out);
        return _failed;
    }

    /// <summary>How much of one pitch is in there.</summary>
    private static double Share(short[] x, double hz)
    {
        double re = 0, im = 0;
        for (int i = 0; i < x.Length / 2; i++)
        {
            re += x[i * 2] / 32768.0 * Math.Cos(2 * Math.PI * hz * i / Clip.Rate);
            im += x[i * 2] / 32768.0 * Math.Sin(2 * Math.PI * hz * i / Clip.Rate);
        }
        return x.Length == 0 ? 0 : 4 * Math.Sqrt(re * re + im * im) / x.Length;
    }

    private static Clip Tone(double hz, double seconds, double gain)
    {
        var data = new short[(int)(seconds * Clip.Rate) * 2];
        for (int i = 0; i < data.Length / 2; i++) data[i * 2] = data[i * 2 + 1] = (short)(Math.Sin(2 * Math.PI * hz * i / Clip.Rate) * gain * 32767);
        return new Clip { Data = data };
    }

    private static float[] Render(PlaySpec spec, string twist, double seconds)
    {
        var player = new VoicePlayer(spec, twist, 0);
        var all = new List<float>();
        var buffer = new float[960];
        while (!player.Finished && all.Count < seconds * Clip.Rate * 2)
        {
            Array.Clear(buffer);
            player.Mix(buffer, 0, 480);
            all.AddRange(buffer);
        }
        return all.ToArray();
    }

    private static double Pitch(float[] x)
    {
        int crossings = 0, from = x.Length / 4, to = x.Length / 2;
        from -= from % 2;
        for (int i = from + 2; i < to; i += 2) if (x[i - 2] < 0 && x[i] >= 0) crossings++;
        return crossings / ((to - from) / 2.0 / Clip.Rate);
    }

    private static void All()
    {
        // The reference case of BS.1770: a 997 Hz sine at 0 dBFS in one channel reads -3.01, in both 0.0 LUFS
        double lufs = Loudness.Measure(Tone(997, 3, 1), 0, 3 * Clip.Rate);
        Check("loudness of the reference tone", Math.Abs(lufs) < 0.1, $"{lufs:0.00} LUFS");
        var quiet = Tone(997, 2, 0.1);
        double gain = Loudness.LevelingGain(quiet, 0, quiet.Frames);
        Check("leveling brings it to the target", Math.Abs(-20 + gain - Loudness.Target) < 0.2, $"{gain} dB");

        var tone = Tone(440, 1, 0.5);
        var spec = new PlaySpec(tone, 0, tone.Frames, 1, 1, 0, 0, false);
        var plain = Render(spec, "", 10);
        Check("plays at its length", Math.Abs(plain.Length / 2.0 / Clip.Rate - 1) < 0.02, $"{plain.Length / 2.0 / Clip.Rate:0.000} s");
        Check("plays at its pitch", Math.Abs(Pitch(plain) - 440) < 5, $"{Pitch(plain):0} Hz");
        var fast = Render(spec, "chipmunk", 10);
        Check("chipmunk raises the pitch", Math.Abs(Pitch(fast) - 660) < 8, $"{Pitch(fast):0} Hz");
        foreach (string twist in VoicePlayer.Twists)
        {
            var x = Render(spec, twist, 10);
            float peak = x.Max(Math.Abs);
            Check($"twist {twist}", x.All(float.IsFinite) && peak is > 0.02f and < 2.5f && x.Length / 2.0 / Clip.Rate < 5, $"peak {peak:0.00}, {x.Length / 2.0 / Clip.Rate:0.00} s");
        }

        double Biggest(float[] x) { double m = 0; for (int i = 2; i < x.Length; i++) m = Math.Max(m, Math.Abs(x[i] - x[i - 2])); return m; }
        var stopper = new VoicePlayer(spec, "", 0);
        var first = new float[9600];
        stopper.Mix(first, 0, 4800);
        stopper.Stop();
        var rest = new float[9600];
        stopper.Mix(rest, 0, 4800);
        Check("stopping doesn't click", stopper.Finished && Biggest(first.Concat(rest).ToArray()) < 0.035, $"{Biggest(first.Concat(rest).ToArray()):0.000}");

        var ramp = new Clip { Data = Enumerable.Range(0, 2000).SelectMany(i => new[] { (short)(i * 10), (short)(i * 10) }).ToArray() };
        var back = Render(new PlaySpec(ramp, 500, 1500, 1, 1, 0, 0, false), "reverse", 1);
        Check("reverse stays inside the trim", back[0] * 32768 is > 14900 and < 15000 && back.Max() * 32768 < 15000, $"{back[0] * 32768:0}");

        var limiter = new Limiter();
        var loud = Enumerable.Range(0, 9600).Select(i => 4f * MathF.Sin(i / 2 * 0.05f)).ToArray();
        limiter.Run(loud, 0, loud.Length);
        Check("limiter holds", loud.Max(Math.Abs) <= 0.961f, $"{loud.Max(Math.Abs):0.000}");

        // files: wav in odd formats, mp3 round trip, silence around the sound
        string dir = Path.Combine(AppPaths.LocalDataDir, "selftest");
        Directory.CreateDirectory(dir);
        string wav = Path.Combine(dir, "my_test-sound (2).wav");
        using (var w = new WaveFileWriter(wav, new WaveFormat(22050, 16, 1)))
            for (int i = 0; i < 22050 * 3; i++)
                w.WriteSample(i is > 22050 and < 44100 ? (float)Math.Sin(i * 0.2) * 0.3f : 0);
        var take = Library.ImportTake(wav);
        Check("silence is trimmed", Math.Abs(take.Start - 1) < 0.02 && Math.Abs(take.End - 2.1) < 0.03 && Math.Abs(take.Duration - 3) < 0.02, $"{take.Start} to {take.End} of {take.Duration}");

        using var library = new Library();
        string board = library.Read(d => d.Boards[0].Id);
        library.AddStarterSounds(board);
        int count = library.Read(d => d.Boards[0].Pads.Count);
        Check("starter sounds load", count >= 12, $"{count}");
        foreach (var p in library.Read(d => d.Boards[0].Pads.ToList()))
        {
            var clip = ClipCache.Get(p.Takes[0].File);
            int a = (int)(p.Takes[0].Start * Clip.Rate), b = (int)(p.Takes[0].End * Clip.Rate);
            Out.Add($"     {p.Name,-16} {p.Takes[0].End - p.Takes[0].Start:0.00} s, {Loudness.Measure(clip, a, b):0.0} LUFS, {p.Takes[0].LevelDb:+0.0;-0.0} dB");
        }
        var pad = library.ImportFile(board, wav);
        Check("file names become names", pad.Name == "My test sound", pad.Name);

        string mp3 = Path.Combine(dir, "long.mp3");
        pad.Takes[0] = Library.SetTrim(take, 0, 3);
        pad.Speed = 0.5; // six seconds long now
        AudioEngine.SaveForDiscord(pad, mp3);
        var decoded = Decoder.Decode(mp3);
        Check("Discord export fits", decoded.Frames / (double)Clip.Rate <= AudioEngine.DiscordSeconds && new FileInfo(mp3).Length < 512 * 1024,
            $"{decoded.Frames / (double)Clip.Rate:0.00} s, {new FileInfo(mp3).Length / 1024} KB");
        Check("mp3 import works", Library.ImportTake(mp3).Duration > 4);

        string pack = Path.Combine(dir, "board.kazoo");
        library.ExportBoard(board, pack);
        var copy = library.ImportPack(pack);
        Check("pack round trip", copy.Pads.Count == count + 1 && copy.Pads[0].Name == library.Read(d => d.Boards[0].Pads[0].Name), $"{copy.Pads.Count} pads");
        File.WriteAllText(Path.Combine(dir, "fake.kazoo"), "nonsense");
        File.WriteAllText(Path.Combine(dir, "fake.mp3"), "nonsense");
        string Error(Action a) { try { a(); return "nothing"; } catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; } }
        string e1 = Error(() => library.ImportPack(Path.Combine(dir, "fake.kazoo"))), e2 = Error(() => Library.ImportTake(Path.Combine(dir, "fake.mp3")));
        Check("damaged pack is refused", e1.StartsWith("InvalidOperation"), e1);
        Check("damaged sound is refused", e2.StartsWith("InvalidOperation"), e2);

        using (var keys = new Platform.Hotkeys())
        {
            // fed by hand: real key presses would land in whatever window is in front
            var log = new List<string>();
            void Wait() => Thread.Sleep(60);
            keys.Pressed += a => { lock (log) log.Add("+" + a); };
            keys.Released += a => { lock (log) log.Add("-" + a); };
            const int f13 = 0x7C, f14 = 0x7D;
            keys.Set(new (Hotkey?, string, bool)[] { (new Hotkey { Key = f13 }, "a", false), (new Hotkey { Key = f14, Ctrl = true }, "b", false), (new Hotkey { Key = f14 }, "stop", true), (null, "c", false) });
            keys.Handle(f13, 0, false, true);
            keys.Handle(f13, 0, false, true); // auto-repeat
            Wait();
            keys.Handle(f13, 0, false, false);
            Wait();
            Check("a hotkey fires once and lets go", string.Join(' ', log) == "+a -a", string.Join(' ', log));
            log.Clear();
            keys.Paused = true;
            foreach (int k in new[] { f13, f14 }) { keys.Handle(k, 0, false, true); Wait(); }
            Check("paused hotkeys stay quiet, stop still works", string.Join(' ', log) == "+stop", string.Join(' ', log));
            keys.Handle(f13, 0, false, false);
            keys.Handle(f14, 0, false, false);
            Wait();
            Hotkey? got = null;
            log.Clear();
            keys.Capture(k => got = k);
            bool swallowed = keys.Handle(0x67, 0, false, true); // numpad 7
            Wait();
            Check("picking a hotkey", swallowed && got?.Label == "Num 7" && log.Count == 0, got?.Label ?? "none");
            keys.Handle(0x67, 0, false, false);
            keys.Capture(k => got = k);
            keys.Handle(0x1B, 0, false, true);
            Wait();
            Check("escape cancels it", got == null);
        }

        // the engine against the clock, without a sound card
        if (!AudioEngine.Silent) return;
        var settings = new Settings { CableId = "test" };
        using var engine = new AudioEngine(() => settings);
        engine.Configure();
        Check("both outputs run", engine.HeadphonesRunning && engine.CableRunning);
        pad = library.Read(d => d.Boards[0].Pads[0]);
        engine.Press(pad);
        Thread.Sleep(120);
        var frame = engine.Frame();
        Check("both hear it", frame.Voices.Count == 1 && frame.Hear > 0.01 && frame.Send > 0.01, $"hear {frame.Hear:0.00}, send {frame.Send:0.00}");
        engine.StopAll();
        Thread.Sleep(900);
        engine.Press(pad, onlyMe: true);
        Thread.Sleep(120);
        frame = engine.Frame();
        Check("a preview stays private", frame.Hear > 0.01 && frame.Send < 0.001 && !engine.IsSending, $"send {frame.Send:0.0000}");
        engine.StopAll();
        Thread.Sleep(900);
        settings.HearOn = false;
        engine.Press(pad);
        Thread.Sleep(120);
        frame = engine.Frame();
        Check("muted for you, not for the others", frame.Hear < 0.001 && frame.Send > 0.01, $"hear {frame.Hear:0.0000}, send {frame.Send:0.00}");
        (settings.HearOn, settings.SendOn) = (true, false);
        engine.ApplyLevels();
        Thread.Sleep(700);
        frame = engine.Frame();
        Check("switched over while playing", frame.Hear > 0.01 && frame.Send < 0.01 && !engine.IsSending, $"hear {frame.Hear:0.00}, send {frame.Send:0.0000}");
        settings.SendOn = true;
        engine.ApplyLevels();
        engine.Press(pad);
        engine.Press(pad);
        Check("restart doesn't pile up", engine.Frame().Voices.Count == 1);
        pad.Mode = "layer";
        engine.Press(pad);
        engine.Press(pad);
        Check("layer does", engine.Frame().Voices.Count == 3);
        engine.StopAll();
        pad.Mode = "loop";
        engine.Press(pad);
        Thread.Sleep((int)((pad.Takes[0].End - pad.Takes[0].Start) * 1000) + 300);
        Check("loop keeps going", engine.IsPlaying(pad.Id));
        Check("second press ends it", !engine.Press(pad) && !engine.IsPlaying(pad.Id));
        pad.Mode = "hold";
        engine.Press(pad);
        engine.Release(pad);
        Check("hold ends on release", !engine.IsPlaying(pad.Id));
        pad.Mode = "restart";
    }
}
#endif
