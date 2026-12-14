using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kazoo.Audio;
using Kazoo.Core;
using Kazoo.Platform;
using NAudio.CoreAudioApi;

namespace Kazoo.UI;

/// <summary>Ties everything together: the tray icon, the windows, the hotkeys and what the pages may ask for.</summary>
public sealed class App : ApplicationContext
{
    private const string CaughtBoard = "Caught";
    private readonly CallWatch _calls;
#if DEBUG
    private bool? _testCall;
#endif
    private static readonly string[] DeviceSettings = { "headphonesId", "micId", "cableId", "sendMic", "autoMic", "catchEnabled", "catchSource" };
    private static readonly string[] OpenSettings =
    {
        "headphonesId", "micId", "cableId", "sendMic", "autoMic", "hearVolume", "sendVolume", "hearOn", "sendOn", "micVolume", "duckWhileTalking", "catchEnabled", "catchSeconds",
        "catchSource", "theme", "animations", "padSize", "startWithWindows", "closeToTray", "checkForUpdates", "setupDone", "filterHint", "joinSound", "leaveSound",
    };
    private static readonly Dictionary<string, string> Links = new()
    {
        ["github"] = Updater.RepoUrl,
        ["releases"] = Updater.RepoUrl + "/releases",
        ["openverse"] = "https://openverse.org",
        ["vbcable"] = "https://vb-audio.com/Cable/",
        ["vbdonate"] = "https://vb-cable.com",
        ["license"] = "https://www.gnu.org/licenses/gpl-3.0.html",
    };

    private readonly SynchronizationContext _ui;
    private readonly NotifyIcon _tray;
    private readonly EventWaitHandle _showSignal, _quitSignal;
    private readonly Library _library = new();
    private readonly AudioEngine _engine;
    private readonly Hotkeys _hotkeys = new();
    private readonly PushToTalk _talk;
    private readonly UpdateService _updates;
    private readonly System.Threading.Timer _talkTimer;
    private readonly Dictionary<string, (int Index, Board Board)> _deletedBoards = new();
    private volatile Settings _settings = Settings.Load();
    private readonly Discover _discover = new();
    private string _wanted = ""; // the last sound picked in Discover. A slow download must not play over it.
    private MainWindow? _window;
    private QuickWindow? _quick;
    private string? _openPad;
    private DateTime _lastSent = DateTime.MinValue;

    public static App? Current { get; private set; }
    public Settings Settings => _settings;
    public void RestoreMic() => _engine?.RestoreMic();

    public App(bool background)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_ui);
        Current = this;
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => RestoreMic(); // Windows shuts down

        _engine = new AudioEngine(() => _settings);
        _engine.DevicesChanged += () => Tell("devices", DeviceStatus());
        _discover.Progress += (id, p) => Tell("arriving", new { id, p });
        _talk = new PushToTalk(_hotkeys.IsHeld);
        _engine.Sending += () =>
        {
            _lastSent = DateTime.UtcNow;
            _talk.Press(_settings.PushToTalk);
        };
        _talkTimer = new System.Threading.Timer(_ =>
        {
            if (_engine.IsSending) _lastSent = DateTime.UtcNow;
            else if (DateTime.UtcNow - _lastSent > TimeSpan.FromMilliseconds(250)) _talk.Release();
        }, null, 100, 50);
        _ = Task.Run(() =>
        {
            CableSetup.RenameOld(_settings);
            _engine.Configure();
            ClipCache.Preload(_library.Read(d => d.Boards.SelectMany(b => b.Pads).OrderBy(p => p.Hotkey == null).ThenByDescending(p => p.Plays)
                .SelectMany(p => p.Takes).Select(t => (t.File, t.Duration)).ToList()));
        });

        _calls = new CallWatch(InTheCall, () => _settings.JoinSound.Length + _settings.LeaveSound.Length > 0);
        _calls.Joined += () => React(_settings.JoinSound, onlyMe: false);
        _calls.Left += () => React(_settings.LeaveSound, onlyMe: true); // the others are gone already

        _hotkeys.Pressed += OnHotkey;
        _hotkeys.Released += action =>
        {
            if (_library.Find(action) is { } pad) _engine.Release(pad);
        };
        BindHotkeys();

        ToolStripManager.Renderer = new DarkMenuRenderer();
        _tray = new NotifyIcon { Icon = AppAssets.Icon("kazoo"), Text = "Kazoo", Visible = !AppPaths.IsIsolatedTestRun };
        _tray.ContextMenuStrip = new ContextMenuStrip { Font = new Font("Segoe UI", 9.5f) };
        _tray.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        BuildMenu();

        _updates = new UpdateService(() => _settings, () => _engine.IsSending || _engine.Cable is { } c && Devices.Listeners(c.MicId).Count > 0, () => Post(Quit));
        _updates.Changed += () => Tell("update", _updates.Status);

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Kazoo-Show" + AppPaths.InstanceSuffix);
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Post(ShowWindow), null, -1, false);

        // the setup asks nicely before it replaces files, so the real mic comes back
        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Kazoo-Quit" + AppPaths.InstanceSuffix);
        ThreadPool.RegisterWaitForSingleObject(_quitSignal, (_, _) => Post(Quit), null, -1, true);

        if (_settings.StartWithWindows && !Autostart.IsEnabled()) Autostart.Apply(true); // keeps the entry pointing at this exe
        if (!background) Post(ShowWindow);
        if (_settings.SearchHotkey != null) Task.Delay(4000).ContinueWith(_ => Post(() => _quick ??= new QuickWindow(this)));
    }

    private void Post(Action action) => _ui.Post(_ => action(), null);

    /// <summary>Sends an event to every open page.</summary>
    private void Tell(string name, object? data) => Post(() =>
    {
        _window?.Tell(name, data);
        _quick?.Tell(name, data);
    });

    private void TellLibrary() => Tell("library", _library.Snapshot());

    // ---------- tray ----------

    private void BuildMenu()
    {
        var menu = _tray.ContextMenuStrip!;
        menu.Items.Clear();
        menu.Items.Add("Open Kazoo", null, (_, _) => ShowWindow());
        menu.Items.Add(new ToolStripMenuItem("Stop all sounds", null, (_, _) => _engine.StopAll()) { ShortcutKeyDisplayString = _settings.StopHotkey?.Label });
        menu.Items.Add(new ToolStripMenuItem("Hotkeys", null, (_, _) => SetPaused(!_hotkeys.Paused)) { Checked = !_hotkeys.Paused });
        menu.Items.Add(new ToolStripSeparator());
        if (_updates?.Status.State == "ready") menu.Items.Add("Restart to update", null, (_, _) => _updates.Install());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        DarkMenuRenderer.Style(menu);
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow(this);
            _window.FormClosed += (_, _) =>
            {
                _window = null;
                _hotkeys.Capture(null);
                if (!_settings.CloseToTray) Quit();
                else if (!_settings.TrayHintShown)
                {
                    _settings.TrayHintShown = true;
                    _settings.Save();
                    _tray.ShowBalloonTip(5000, "Kazoo is still here", "Your hotkeys keep working. Quit from this icon.", ToolTipIcon.None);
                }
            };
            _window.Show();
        }
        else
        {
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Activate();
        }
        if (_openPad is { } pad)
        {
            _openPad = null;
            Tell("openPad", pad);
        }
    }

    private void Quit()
    {
        _tray.Visible = false;
        ExitThread();
    }

    // ---------- hotkeys ----------

    private void BindHotkeys()
    {
        var s = _settings;
        var pads = _library.Read(d => d.Boards.SelectMany(b => b.Pads).Select(p => (p.Hotkey, p.Id, false)).ToList());
        _hotkeys.Set(new[]
        {
            (s.StopHotkey, "#stop", true), (s.PauseHotkey, "#pause", true), (s.SearchHotkey, "#search", false),
            (s.CatchHotkey, "#catch", false), (s.RandomHotkey, "#random", false),
        }.Concat(pads));
    }

    private void OnHotkey(string action)
    {
        switch (action)
        {
            case "#stop": _engine.StopAll(); break;
            case "#pause": SetPaused(!_hotkeys.Paused); break;
            case "#search": Post(() => (_quick ??= new QuickWindow(this)).Toggle()); break;
            case "#catch": CatchNow(fromHotkey: true); break;
            case "#random":
                var all = _library.Read(d => d.Boards.SelectMany(b => b.Pads).ToList());
                if (all.Count > 0) Press(all[Random.Shared.Next(all.Count)]);
                break;
            default:
                if (_library.Find(action) is { } pad) Press(pad);
                break;
        }
    }

    private IEnumerable<string> InTheCall()
    {
#if DEBUG
        if (_testCall is { } pretend) return pretend ? new[] { "Discord" } : Array.Empty<string>();
#endif
        return _engine.Cable is { } cable ? Devices.Listeners(cable.MicId) : new List<string>();
    }

    /// <summary>Plays the sound somebody picked for an event.</summary>
    private void React(string sound, bool onlyMe)
    {
        Pad? pad;
        if (sound.StartsWith("board:", StringComparison.Ordinal))
        {
            var pads = _library.Read(d => d.Boards.FirstOrDefault(b => b.Id == sound[6..])?.Pads.ToList());
            pad = pads is { Count: > 0 } ? pads[Random.Shared.Next(pads.Count)] : null;
        }
        else pad = sound.Length > 0 ? _library.Find(sound) : null;
        if (pad == null) return;
        try { Press(pad, onlyMe, once: true); }
        catch (Exception ex) { Log.Warn($"The reaction sound didn't play: {ex.Message}"); }
    }

    private void SetPaused(bool paused)
    {
        _hotkeys.Paused = paused;
        Tell("paused", paused);
    }

    private void Press(Pad pad, bool onlyMe = false, bool once = false)
    {
        try
        {
            if (!_engine.Press(pad, onlyMe, once)) return;
            _library.Change(_ => pad.Plays++);
            Tell("hit", pad.Id);
        }
        catch (Exception ex)
        {
            Log.Warn($"{pad.Name} couldn't play: {ex.Message}");
            Tell("problem", $"{pad.Name}: {ex.Message}");
        }
    }

    private string? CatchNow(bool fromHotkey)
    {
        try
        {
            if (!_settings.CatchEnabled) throw new InvalidOperationException("Catch is switched off");
            string file = _engine.Catch(_settings.CatchSeconds) ?? throw new InvalidOperationException("It was quiet, so there was nothing to catch");
            string board = "";
            _library.Change(d =>
            {
                var target = d.Boards.FirstOrDefault(b => b.Name == CaughtBoard);
                if (target == null) d.Boards.Add(target = new Board { Name = CaughtBoard });
                board = target.Id;
            });
            var pad = _library.AddPad(board, "Caught at " + DateTime.Now.ToString("HH:mm:ss"), Library.Measure(file, trim: true));
            TellLibrary();
            if (fromHotkey)
            {
                Tell("caught", pad.Id);
                Post(() =>
                {
                    if (_window is { } w && Form.ActiveForm == w) return;
                    _openPad = pad.Id;
                    _tray.ShowBalloonTip(3000, "Got it", "It's on your Caught board. Click to trim it.", ToolTipIcon.None);
                });
            }
            return pad.Id;
        }
        catch (InvalidOperationException ex) when (fromHotkey)
        {
            Tell("problem", ex.Message);
            return null;
        }
    }

    // ---------- what the pages ask for ----------

    public object Frame()
    {
        var f = _engine.Frame();
        return new { voices = f.Voices, mic = Math.Round(f.Mic, 3), send = Math.Round(f.Send, 3), hear = Math.Round(f.Hear, 3), @catch = Math.Round(f.Catch, 3) };
    }

    private object DeviceStatus() => new
    {
        cable = _engine.Cable,
        cableRunning = _engine.CableRunning,
        headphonesRunning = _engine.HeadphonesRunning,
        headphonesId = _engine.HeadphonesId,
        micId = _engine.MicId,
        catchRunning = _engine.CatchRunning,
        catchProblem = _engine.CatchProblem,
    };

    private Pad PadOrThrow(string id) => _library.Find(id) ?? throw new InvalidOperationException("That sound is gone");

    public async Task<object?> Dispatch(Form window, string method, JsonObject p, IReadOnlyList<string> files)
    {
        string Str(string key) => p[key]?.GetValue<string>() ?? "";
        double Num(string key) => p[key]?.GetValue<double>() ?? 0;
        bool Flag(string key) => p[key]?.GetValue<bool>() ?? false;

        switch (method)
        {
            case "app.init":
                return new
                {
                    library = _library.Snapshot(), settings = _settings, devices = DeviceStatus(), version = Updater.Current.ToString(), update = _updates.Status,
                    paused = _hotkeys.Paused, twist = _engine.Twist, colors = Library.Colors, catchSupported = CatchBuffer.Supported,
                };

            // playing
            case "pad.press":
                var pressed = PadOrThrow(Str("id"));
                bool onlyMe = Flag("onlyMe"), once = Flag("once");
                await Task.Run(() => Press(pressed, onlyMe, once));
                return null;
            case "logo.play":
                await Task.Run(() => _engine.PlayOwn("#logo", Path.Combine(AppPaths.StarterDir, "logo.mp3")));
                return null;
            case "pad.release":
                if (_library.Find(Str("id")) is { } released) _engine.Release(released);
                return null;
            case "pad.stop": _engine.StopPad(Str("id")); return null;
            case "stop": _engine.StopAll(); return null;
            case "twist":
                _engine.SetTwist(Str("name"));
                Tell("twist", _engine.Twist);
                return null;
            case "pause": SetPaused(Flag("on")); return null;

            // changing pads
            case "pad.update":
            {
                var pad = PadOrThrow(Str("id"));
                double? Maybe(string key) => p[key]?.GetValue<double>();
                _library.Change(_ =>
                {
                    if (p["name"] != null) pad.Name = Library.Short(Str("name"), 60, pad.Name);
                    Library.ApplyStyle(pad, p["emoji"]?.GetValue<string>(), p["color"]?.GetValue<string>(), p["mode"]?.GetValue<string>(), Maybe("volume"),
                        p["level"]?.GetValue<bool>(), Maybe("speed"), Maybe("fadeIn"), Maybe("fadeOut"));
                    if (p["emoji"] != null) pad.Image = "";
                });
                return pad;
            }
            case "pad.hotkey":
            {
                var pad = PadOrThrow(Str("id"));
                if (await CaptureHotkey() is not { } key) return new { cancelled = true };
                string? was = TakeHotkey(key, pad.Id, "");
                _library.Change(_ => pad.Hotkey = key);
                BindHotkeys();
                TellLibrary();
                return new { hotkey = key, tookFrom = was };
            }
            case "pad.clearHotkey":
            {
                var pad = PadOrThrow(Str("id"));
                _library.Change(_ => pad.Hotkey = null);
                BindHotkeys();
                TellLibrary();
                return null;
            }
            case "pad.trim":
            {
                var pad = PadOrThrow(Str("id"));
                var take = pad.Takes[(int)Num("take")];
                double start = Num("start"), end = Num("end");
                await Task.Run(() => _library.Change(_ => Library.SetTrim(take, start, end)));
                return pad;
            }
            case "pad.wave":
            {
                var take = PadOrThrow(Str("id")).Takes[(int)Num("take")];
                int count = Math.Clamp((int)Num("count"), 10, 2000);
                return await Task.Run(() =>
                {
                    var clip = ClipCache.Get(take.File);
                    return Loudness.Peaks(clip, 0, clip.Frames, count);
                });
            }
            case "pad.delete":
                _engine.StopPad(Str("id"));
                _library.Delete(Str("id"));
                BindHotkeys();
                TellLibrary();
                return null;
            case "pad.restore":
                _library.Restore(Str("id"));
                BindHotkeys();
                TellLibrary();
                return null;
            case "pad.move":
                _library.Move(Str("id"), Str("board"), (int)Num("index"));
                TellLibrary();
                return null;
            case "pad.duplicate":
            {
                var copy = JsonSerializer.Deserialize<Pad>(JsonSerializer.Serialize(PadOrThrow(Str("id"))))!;
                string from = copy.Id;
                copy.Id = Library.NewId();
                copy.Hotkey = null;
                copy.Plays = 0;
                _library.Change(d =>
                {
                    var board = d.Boards.First(b => b.Pads.Any(x => x.Id == from));
                    board.Pads.Insert(board.Pads.FindIndex(x => x.Id == from) + 1, copy);
                });
                TellLibrary();
                return copy.Id;
            }
            case "pad.addTakes":
            {
                var pad = PadOrThrow(Str("id"));
                var paths = files.Count > 0 ? files : PickFiles(window, "Add variations", multi: true, SoundFilter);
                foreach (string path in paths)
                {
                    var take = await Task.Run(() => Library.ImportTake(path));
                    _library.Change(_ => pad.Takes.Add(take));
                }
                TellLibrary();
                return pad;
            }
            case "pad.removeTake":
            {
                var pad = PadOrThrow(Str("id"));
                int index = (int)Num("take");
                _library.Change(_ => { if (pad.Takes.Count > 1 && index < pad.Takes.Count) pad.Takes.RemoveAt(index); });
                TellLibrary();
                return pad;
            }
            case "pad.image":
            {
                var pad = PadOrThrow(Str("id"));
                string? path = files.Count > 0 ? files[0] : PickFiles(window, "Choose a picture", multi: false, "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.webp").FirstOrDefault();
                if (path == null) return pad;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (!Library.ImageTypes.Contains(ext)) throw new InvalidOperationException("That isn't a picture Kazoo can show");
                if (new FileInfo(path).Length > 20_000_000) throw new InvalidOperationException("That picture is too big. Up to 20 MB works.");
                string name = Library.NewId() + ext;
                File.Copy(path, Path.Combine(AppPaths.ImagesDir, name));
                _library.Change(_ => pad.Image = name);
                TellLibrary();
                return pad;
            }
            case "pad.discord":
            {
                var pad = PadOrThrow(Str("id"));
                if (PickTarget(window, "Save for Discord's soundboard", pad.Name, "MP3|*.mp3") is not { } path) return false;
                await Task.Run(() => AudioEngine.SaveForDiscord(pad, path));
                return true;
            }

            // boards
            case "board.add":
            {
                var board = new Board { Name = Library.Short(Str("name"), 40, "New board") };
                _library.Change(d => d.Boards.Add(board));
                TellLibrary();
                return board.Id;
            }
            case "board.rename":
                _library.Change(d => { if (d.Boards.FirstOrDefault(b => b.Id == Str("id")) is { } b) b.Name = Library.Short(Str("name"), 40, b.Name); });
                TellLibrary();
                return null;
            case "board.move":
                _library.Change(d =>
                {
                    int from = d.Boards.FindIndex(b => b.Id == Str("id"));
                    if (from < 0) return;
                    var board = d.Boards[from];
                    d.Boards.RemoveAt(from);
                    d.Boards.Insert(Math.Clamp((int)Num("index"), 0, d.Boards.Count), board);
                });
                TellLibrary();
                return null;
            case "board.delete":
                _library.Change(d =>
                {
                    int i = d.Boards.FindIndex(b => b.Id == Str("id"));
                    if (i < 0) return;
                    _deletedBoards[d.Boards[i].Id] = (i, d.Boards[i]);
                    d.Boards.RemoveAt(i);
                    if (d.Boards.Count == 0) d.Boards.Add(new Board { Name = "My sounds" });
                });
                BindHotkeys();
                TellLibrary();
                return null;
            case "board.restore":
                _library.Change(d => { if (_deletedBoards.Remove(Str("id"), out var old)) d.Boards.Insert(Math.Min(old.Index, d.Boards.Count), old.Board); });
                BindHotkeys();
                TellLibrary();
                return null;
            case "board.export":
            {
                string id = Str("id"), name = _library.Read(d => d.Boards.First(b => b.Id == id).Name);
                if (PickTarget(window, "Save this board as a pack", name, "Kazoo pack|*.kazoo") is not { } path) return false;
                await Task.Run(() => _library.ExportBoard(id, path));
                return true;
            }

            // adding sounds
            case "import.pick":
                return await Import(Str("board"), PickFiles(window, "Add sounds", multi: true, SoundFilter));
            case "import.files":
                return await Import(Str("board"), files);
            case "starter.add":
            {
                string board = Str("board");
                await Task.Run(() => _library.AddStarterSounds(board));
                TellLibrary();
                return null;
            }
            case "record.start": await Task.Run(_engine.BeginRecording); return null;
            case "record.stop":
            {
                bool keep = Flag("keep");
                string? file = await Task.Run(() => _engine.EndRecording(keep));
                if (file == null) return null;
                var take = await Task.Run(() => Library.Measure(file, trim: true));
                var pad = _library.AddPad(Str("board"), "Recording " + DateTime.Now.ToString("HH:mm"), take);
                TellLibrary();
                return pad.Id;
            }
            case "catch": return await Task.Run(() => CatchNow(fromHotkey: false));

            // sounds from the web
            case "discover.search": return await _discover.Search(Str("text"), Flag("songs"), (int)Num("page"));
            case "discover.play":
            {
                string id = Str("id");
                if (_wanted.Length > 0 && _wanted != id) _discover.Forget(_wanted);
                _wanted = id;
                if (id.Length == 0) return null;
                var (sound, file) = _discover.Load(id);
                try { await file.Ready; }
                catch (OperationCanceledException) { return null; } // something else was picked
                if (_wanted == id) await Task.Run(() => _engine.Listen("find:" + id, file, sound.Seconds));
                return null;
            }
            case "discover.add":
            {
                var pad = await _discover.Add(_library, Str("board"), Str("id"));
                TellLibrary();
                return pad.Id;
            }

            // devices
            case "devices":
                return await Task.Run(() => new
                {
                    outputs = Devices.List(DataFlow.Render), inputs = Devices.List(DataFlow.Capture), cables = Devices.Cables(),
                    status = DeviceStatus(),
                });
            case "listeners":
            {
                var cable = _engine.Cable;
                return await Task.Run(() => Devices.Connections(cable));
            }
            case "mic.want":
            {
                bool want = Flag("on");
                await Task.Run(() => _engine.WantMic(want));
                return null;
            }
            case "cable.install":
            {
                string outcome = await Task.Run(() => CableSetup.Install(step => Tell("cableStep", step)));
                if (outcome != "cancelled") { _settings.OwnsCable = true; _settings.Save(); }
                if (outcome == "ready") await Task.Run(() => UseCable((Devices.OwnCable() ?? Devices.Cables().First()).Id));
                return outcome;
            }
            case "cable.use":
            {
                string id = Str("id");
                await Task.Run(() => UseCable(id));
                return null;
            }
            case "cable.hear": return await _engine.HearYourself(4);

            // settings
            case "settings.set": return await ChangeSettings(p);
            case "hotkey.set":
            {
                string name = Str("name");
                if (await CaptureHotkey() is not { } key) return new { cancelled = true };
                string? was = name == "pushToTalk" ? null : TakeHotkey(key, "", name);
                SetNamedHotkey(name, key);
                return new { settings = _settings, tookFrom = was };
            }
            case "hotkey.clear":
                SetNamedHotkey(Str("name"), null);
                return new { settings = _settings };
            case "hotkey.cancel": _hotkeys.Capture(null); _captureDone?.TrySetResult(null); return null;
            case "update.check": await _updates.CheckAsync(download: true); return _updates.Status;
            case "update.install": _updates.Install(); return null;
            case "open":
                if (Links.TryGetValue(Str("link"), out string? url)) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                else if (Str("link") == "credit" && Discover.Clean(new Credit { Page = Str("page") }) is { Page.Length: > 0 } credit)
                    Process.Start(new ProcessStartInfo(credit.Page) { UseShellExecute = true });
                else if (Str("link") == "memes")
                    Process.Start(new ProcessStartInfo("https://www.myinstants.com/en/search/?name=" + Uri.EscapeDataString(Str("text"))) { UseShellExecute = true });
                else if (Str("link") == "data") Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true });
                return null;
            case "quick.close": _quick?.Dismiss(); return null;
#if DEBUG
            case "test.call": _testCall = Flag("on"); return null;
            case "test.hotkey": OnHotkey(Str("action")); return null;
#endif
            default: throw new InvalidOperationException($"Unknown request {method}");
        }
    }

    private static string SoundFilter => "Sounds, videos and packs|" + string.Join(';', Library.AudioTypes.Append(".kazoo").Select(t => "*" + t)) + "|All files|*.*";

    private static IReadOnlyList<string> PickFiles(Form owner, string title, bool multi, string filter)
    {
        using var dialog = new OpenFileDialog { Title = title, Multiselect = multi, Filter = filter };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileNames : Array.Empty<string>();
    }

    private static string? PickTarget(Form owner, string title, string name, string filter)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
        using var dialog = new SaveFileDialog { Title = title, FileName = name, Filter = filter };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task<object> Import(string board, IReadOnlyList<string> paths)
    {
        var all = paths.SelectMany(path => Directory.Exists(path)
            ? Directory.EnumerateFiles(path).Where(f => Library.AudioTypes.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).Take(500)
            : new[] { path }).ToList();
        var added = new List<string>();
        var failed = new List<object>();
        string? openBoard = null;
        for (int i = 0; i < all.Count; i++)
        {
            string path = all[i];
            if (all.Count > 3) Tell("importing", new { done = i, total = all.Count });
            try
            {
                if (Path.GetExtension(path).Equals(".kazoo", StringComparison.OrdinalIgnoreCase)) openBoard = (await Task.Run(() => _library.ImportPack(path))).Id;
                else added.Add((await Task.Run(() => _library.ImportFile(board, path))).Id);
            }
            catch (Exception ex)
            {
                Log.Warn($"Importing failed: {ex.Message}");
                failed.Add(new { name = Path.GetFileName(path), error = ex.Message });
            }
        }
        if (all.Count > 3) Tell("importing", null);
        if (added.Count > 0 || openBoard != null) TellLibrary();
        return new { added, failed, openBoard };
    }

    private void UseCable(string id)
    {
        if (CableSetup.IsOurs(_settings)) _settings.OwnsCable = true;
        if (_settings.OwnsCable) CableSetup.Tidy(true); // after a restart the devices only show up now
        _settings.CableId = id;
        _settings.Save();
        _engine.Configure();
        Tell("settings", _settings);
    }

    private TaskCompletionSource<Hotkey?>? _captureDone;

    private async Task<Hotkey?> CaptureHotkey()
    {
        _captureDone?.TrySetResult(null);
        var done = _captureDone = new TaskCompletionSource<Hotkey?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hotkeys.Capture(key => done.TrySetResult(key));
        return await done.Task;
    }

    /// <summary>Frees a key combination everywhere else. Returns what had it before.</summary>
    private string? TakeHotkey(Hotkey key, string padId, string setting)
    {
        string? was = _library.FreeHotkey(key, padId);
        foreach (var (name, label) in new[] { ("stopHotkey", "Stop all"), ("searchHotkey", "Quick search"), ("catchHotkey", "Catch"), ("pauseHotkey", "Hotkeys on and off"), ("randomHotkey", "Random sound") })
        {
            if (name == setting || !key.SameKeys(NamedHotkey(name))) continue;
            SetNamedHotkey(name, null);
            was = label;
        }
        if (was != null) TellLibrary();
        return was;
    }

    private Hotkey? NamedHotkey(string name) => name switch
    {
        "stopHotkey" => _settings.StopHotkey, "searchHotkey" => _settings.SearchHotkey, "catchHotkey" => _settings.CatchHotkey,
        "pauseHotkey" => _settings.PauseHotkey, "randomHotkey" => _settings.RandomHotkey, _ => null,
    };

    private void SetNamedHotkey(string name, Hotkey? key)
    {
        var s = _settings;
        switch (name)
        {
            case "stopHotkey": s.StopHotkey = key; break;
            case "searchHotkey": s.SearchHotkey = key; break;
            case "catchHotkey": s.CatchHotkey = key; break;
            case "pauseHotkey": s.PauseHotkey = key; break;
            case "randomHotkey": s.RandomHotkey = key; break;
            case "pushToTalk": s.PushToTalk = key; break;
        }
        s.Save();
        BindHotkeys();
        Tell("settings", s);
    }

    private async Task<object> ChangeSettings(JsonObject patch)
    {
        var merged = JsonSerializer.SerializeToNode(_settings, Settings.Json)!.AsObject();
        foreach (var (key, value) in patch)
            if (OpenSettings.Contains(key)) merged[key] = value?.DeepClone();
        _settings = merged.Deserialize<Settings>(Settings.Json)!;
        _settings.Save();
        if (patch.ContainsKey("startWithWindows")) Autostart.Apply(_settings.StartWithWindows);
        if (patch.Any(x => DeviceSettings.Contains(x.Key))) await Task.Run(_engine.Configure);
        else _engine.ApplyLevels();
        Tell("settings", _settings);
        return _settings;
    }

    public void RememberWindow(int[] bounds)
    {
        _settings.Window = bounds;
        _settings.Save();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _talkTimer.Dispose();
            _talk.Dispose(); // never leave the key held down
            _calls.Dispose();
            _hotkeys.Dispose();
            _updates.Dispose();
            _engine.Dispose();
            _library.Dispose();
            _quick?.Dispose();
            _tray.Dispose();
            _discover.Dispose();
            _showSignal.Dispose();
            _quitSignal.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class AppAssets
{
    public static Icon Icon(string name)
    {
        using var stream = typeof(AppAssets).Assembly.GetManifestResourceStream($"Kazoo.Assets.{name}.ico")!;
        return new Icon(stream);
    }

    public static Icon AppIcon() => Icon("kazoo");
}
