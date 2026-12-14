using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kazoo.Audio;

namespace Kazoo.Core;

/// <summary>One audio file behind a pad. A pad with several plays a random one each time.</summary>
public sealed class Take
{
    public string File { get; set; } = "";
    public double Duration { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    /// <summary>What brings this file to the common loudness, in dB.</summary>
    public double LevelDb { get; set; }
    public int[] Peaks { get; set; } = Array.Empty<int>(); // 0 to 100, drawn on the pad
}

public sealed class Pad
{
    public string Id { get; set; } = Library.NewId();
    public string Name { get; set; } = "";
    public string Emoji { get; set; } = "";
    public string Image { get; set; } = "";
    public string Color { get; set; } = "tangerine";
    public Hotkey? Hotkey { get; set; }
    public double Volume { get; set; } = 1;
    public bool Level { get; set; } = true;
    public double Speed { get; set; } = 1;
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }
    public string Mode { get; set; } = "restart"; // restart | layer | toggle | loop | hold
    public int Plays { get; set; }
    public List<Take> Takes { get; set; } = new();
    public Credit? Credit { get; set; }
}

public sealed class Board
{
    public string Id { get; set; } = Library.NewId();
    public string Name { get; set; } = "Sounds";
    public List<Pad> Pads { get; set; } = new();
}

public sealed class LibraryData
{
    public int Version { get; set; } = 1;
    public List<Board> Boards { get; set; } = new();
}

/// <summary>
/// Boards, pads and their files in %AppData%\Kazoo. Imported sounds are copied in, so moving or deleting the original
/// never breaks a pad. Deleted pads leave their file behind for 30 days.
/// </summary>
public sealed class Library : IDisposable
{
    public static readonly string[] Colors = { "tangerine", "lemon", "mint", "sky", "grape", "rose", "bone" };
    public static readonly string[] AudioTypes =
        { ".mp3", ".wav", ".ogg", ".opus", ".oga", ".m4a", ".aac", ".flac", ".wma", ".mp4", ".mov", ".m4v" };
    public static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg", ".gif", ".webp" };
    private const long MaxPackFile = 200L * 1024 * 1024;

    private static string FilePath => Path.Combine(AppPaths.DataDir, "library.json");
    private readonly object _gate = new();
    private readonly object _fileGate = new();
    private readonly System.Threading.Timer _saver;
    private readonly Dictionary<string, (Board Board, int Index, Pad Pad)> _deleted = new();
    private LibraryData _data = new();
    private int _nextColor;

    public Library()
    {
        _saver = new System.Threading.Timer(_ => SaveNow());
        foreach (string path in new[] { FilePath, FilePath + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                _data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(path), Settings.Json) ?? new();
                if (_data.Boards.Count > 0) break;
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't read {Path.GetFileName(path)}: {ex.Message}");
                try { File.Copy(path, path + ".damaged", overwrite: true); } catch { }
            }
        }
        if (_data.Boards.Count == 0) _data.Boards.Add(new Board { Name = "My sounds" });
        _nextColor = _data.Boards.Sum(b => b.Pads.Count);
        _ = Task.Run(CleanUp);
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public T Read<T>(Func<LibraryData, T> read)
    {
        lock (_gate) return read(_data);
    }

    public void Change(Action<LibraryData> change)
    {
        lock (_gate) change(_data);
        _saver.Change(400, Timeout.Infinite);
    }

    /// <summary>The whole library as JSON, taken under the lock.</summary>
    public JsonElement Snapshot()
    {
        lock (_gate) return JsonSerializer.SerializeToElement(_data, Settings.Json);
    }

    public Pad? Find(string id)
    {
        lock (_gate) return _data.Boards.SelectMany(b => b.Pads).FirstOrDefault(p => p.Id == id);
    }

    private Board BoardOrFirst(string id) => _data.Boards.FirstOrDefault(b => b.Id == id) ?? _data.Boards[0];

    /// <summary>Copies an audio file in, measures it and returns it as a take.</summary>
    public static Take ImportTake(string source)
    {
        string ext = Path.GetExtension(source).ToLowerInvariant();
        if (!AudioTypes.Contains(ext)) throw new InvalidOperationException($"{Path.GetFileName(source)} isn't a sound Kazoo can play");
        string name = NewId() + ext, target = Path.Combine(AppPaths.SoundsDir, name);
        File.Copy(source, target);
        try
        {
            return Measure(name, trim: true);
        }
        catch
        {
            try { File.Delete(target); } catch { }
            throw;
        }
    }

    public static Take Measure(string file, bool trim)
    {
        var clip = ClipCache.Get(file);
        if (clip.Frames < 480) throw new InvalidOperationException("There is no sound in that file");
        var (start, end) = trim ? Loudness.FindSound(clip) : (0, clip.Frames);
        return new Take
        {
            File = file,
            Duration = Math.Round((double)clip.Frames / Clip.Rate, 3),
            Start = Math.Round((double)start / Clip.Rate, 3),
            End = Math.Round((double)end / Clip.Rate, 3),
            LevelDb = Loudness.LevelingGain(clip, start, end),
            Peaks = Loudness.Peaks(clip, start, end, 48),
        };
    }

    public static Take SetTrim(Take take, double start, double end)
    {
        take.Start = Math.Round(InRange(start, 0, Math.Max(0, take.Duration - 0.02), 0), 3);
        take.End = Math.Round(InRange(end, take.Start + 0.02, Math.Max(take.Start + 0.02, take.Duration), take.Duration), 3);
        var clip = ClipCache.Get(take.File);
        int a = (int)(take.Start * Clip.Rate), b = Math.Min(clip.Frames, (int)(take.End * Clip.Rate));
        take.Peaks = Loudness.Peaks(clip, a, b, 48);
        take.LevelDb = Loudness.LevelingGain(clip, a, b);
        return take;
    }

    public Pad AddPad(string boardId, string name, Take take, string? emoji = null, string? color = null)
    {
        var pad = new Pad { Name = name, Emoji = emoji ?? "" };
        pad.Takes.Add(take);
        Change(d =>
        {
            pad.Color = color ?? Colors[_nextColor++ % Colors.Length];
            BoardOrFirst(boardId).Pads.Add(pad);
        });
        return pad;
    }

    public Pad ImportFile(string boardId, string path) => AddPad(boardId, NiceName(path), ImportTake(path));

    /// <summary>"vine-boom_sound_effect (1).mp3" becomes "Vine boom sound effect".</summary>
    private static string NiceName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Replace('-', ' ');
        name = Regex.Replace(name, @"\s*\(\d+\)$", "");
        name = Regex.Replace(name, @"\s+", " ").Trim();
        if (name.Length == 0) name = "Sound";
        if (name.Length > 60) name = name[..60].Trim();
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    public void Delete(string padId) => Change(d =>
    {
        foreach (var board in d.Boards)
        {
            int i = board.Pads.FindIndex(p => p.Id == padId);
            if (i < 0) continue;
            _deleted[padId] = (board, i, board.Pads[i]);
            board.Pads.RemoveAt(i);
            return;
        }
    });

    public void Restore(string padId) => Change(d =>
    {
        if (!_deleted.Remove(padId, out var old)) return;
        var board = d.Boards.Contains(old.Board) ? old.Board : d.Boards[0];
        board.Pads.Insert(Math.Min(old.Index, board.Pads.Count), old.Pad);
    });

    public void Move(string padId, string boardId, int index) => Change(d =>
    {
        var from = d.Boards.FirstOrDefault(b => b.Pads.Any(p => p.Id == padId));
        var to = d.Boards.FirstOrDefault(b => b.Id == boardId);
        if (from == null || to == null) return;
        var pad = from.Pads.First(p => p.Id == padId);
        from.Pads.Remove(pad);
        to.Pads.Insert(index < 0 ? to.Pads.Count : Math.Min(index, to.Pads.Count), pad);
    });

    /// <summary>Takes a hotkey away from whichever pad has it, so one key never plays two sounds by accident.</summary>
    public string? FreeHotkey(Hotkey hotkey, string exceptId)
    {
        string? was = null;
        Change(d =>
        {
            foreach (var pad in d.Boards.SelectMany(b => b.Pads))
            {
                if (pad.Id == exceptId || !hotkey.SameKeys(pad.Hotkey)) continue;
                pad.Hotkey = null;
                was = pad.Name;
            }
        });
        return was;
    }

    public void AddStarterSounds(string boardId)
    {
        using var list = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppPaths.StarterDir, "starter.json")));
        foreach (var item in list.RootElement.EnumerateArray())
        {
            string Text(string key) => item.GetProperty(key).GetString()!;
            AddPad(boardId, Text("name"), ImportTake(Path.Combine(AppPaths.StarterDir, Text("file"))), Text("emoji"), Text("color"));
        }
    }

    // ---------- packs ----------

    /// <summary>A board as one file to send to a friend: a zip with board.json and the sounds and pictures it uses.</summary>
    public void ExportBoard(string boardId, string target)
    {
        Board copy;
        lock (_gate)
            copy = JsonSerializer.Deserialize<Board>(JsonSerializer.Serialize(_data.Boards.First(b => b.Id == boardId), Settings.Json), Settings.Json)!;
        foreach (var pad in copy.Pads)
        {
            pad.Hotkey = null; // your keys are yours
            pad.Plays = 0;
        }
        File.Delete(target);
        using var zip = ZipFile.Open(target, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("board.json").Open()))
            writer.Write(JsonSerializer.Serialize(copy, Settings.Json));
        foreach (string file in copy.Pads.SelectMany(p => p.Takes).Select(t => t.File).Distinct())
            zip.CreateEntryFromFile(Path.Combine(AppPaths.SoundsDir, file), "sounds/" + file);
        foreach (string file in copy.Pads.Select(p => p.Image).Where(i => i.Length > 0).Distinct())
            if (File.Exists(Path.Combine(AppPaths.ImagesDir, file))) zip.CreateEntryFromFile(Path.Combine(AppPaths.ImagesDir, file), "images/" + file);
    }

    /// <summary>
    /// Adds a pack as a new board. Packs come from other people, so nothing in them is trusted: files get fresh names,
    /// only known types are unpacked, every sound is decoded and measured again and all values are put in range.
    /// </summary>
    public Board ImportPack(string path)
    {
        const string notAPack = "That isn't a Kazoo pack";
        Board source;
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new InvalidOperationException(notAPack); }
        using var _ = zip;
        var entry = zip.GetEntry("board.json");
        if (entry == null || entry.Length > 20_000_000) throw new InvalidOperationException(notAPack);
        using (var reader = new StreamReader(entry.Open()))
        {
            try { source = JsonSerializer.Deserialize<Board>(reader.ReadToEnd(), Settings.Json) ?? throw new InvalidOperationException(notAPack); }
            catch (JsonException) { throw new InvalidOperationException(notAPack); }
        }

        string? Unpack(string folder, string? name, string[] types, string targetDir)
        {
            string ext = Path.GetExtension(name ?? "").ToLowerInvariant();
            var file = zip.GetEntry(folder + "/" + name);
            if (file == null || !types.Contains(ext)) return null;
            string fresh = NewId() + ext;
            using var input = file.Open();
            using var output = File.Create(Path.Combine(targetDir, fresh));
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = input.Read(buffer)) > 0)
            {
                if ((total += n) > MaxPackFile) throw new InvalidOperationException("A file in that pack is far too big");
                output.Write(buffer, 0, n);
            }
            return fresh;
        }

        var result = new Board { Name = Short(source.Name, 40, "Imported") };
        foreach (var from in (source.Pads ?? new()).Take(500))
        {
            var pad = new Pad { Name = Short(from.Name, 60, "Sound"), Credit = Discover.Clean(from.Credit) };
            ApplyStyle(pad, from.Emoji, from.Color, from.Mode, from.Volume, from.Level, from.Speed, from.FadeIn, from.FadeOut);
            foreach (var t in (from.Takes ?? new()).Take(20))
            {
                if (Unpack("sounds", t.File, AudioTypes, AppPaths.SoundsDir) is not { } file) continue;
                try { pad.Takes.Add(SetTrim(Measure(file, trim: false), t.Start, t.End)); }
                catch (Exception ex) { Log.Warn($"A sound in the pack was skipped: {ex.Message}"); }
            }
            if (pad.Takes.Count == 0) continue;
            if (!string.IsNullOrEmpty(from.Image)) pad.Image = Unpack("images", from.Image, ImageTypes, AppPaths.ImagesDir) ?? "";
            result.Pads.Add(pad);
        }
        if (result.Pads.Count == 0) throw new InvalidOperationException("There are no playable sounds in that pack");
        Change(d => d.Boards.Add(result));
        return result;
    }

    public static string Short(string? text, int max, string fallback)
    {
        text = (text ?? "").Trim();
        return text.Length == 0 ? fallback : text.Length > max ? text[..max] : text;
    }

    /// <summary>Sets whatever is given, with every value put in range. Null leaves things as they are.</summary>
    public static void ApplyStyle(Pad pad, string? emoji, string? color, string? mode, double? volume, bool? level, double? speed, double? fadeIn, double? fadeOut)
    {
        if (emoji != null) pad.Emoji = emoji.Length > 16 ? "" : emoji;
        if (color != null && Colors.Contains(color)) pad.Color = color;
        if (mode is "restart" or "layer" or "toggle" or "loop" or "hold") pad.Mode = mode;
        if (volume is { } v) pad.Volume = InRange(v, 0, 2, 1);
        if (level is { } l) pad.Level = l;
        if (speed is { } s) pad.Speed = InRange(s, 0.5, 2, 1);
        if (fadeIn is { } fi) pad.FadeIn = InRange(fi, 0, 10, 0);
        if (fadeOut is { } fo) pad.FadeOut = InRange(fo, 0, 10, 0);
    }

    private static double InRange(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    public void SaveNow()
    {
        try
        {
            lock (_fileGate)
            {
                string json;
                lock (_gate) json = JsonSerializer.Serialize(_data, Settings.Json);
                SafeFile.WriteAllText(FilePath, json);
            }
        }
        catch (Exception ex) { Log.Error("Saving the library failed", ex); }
    }

    /// <summary>Removes files no pad has used for 30 days. A small marker file remembers since when.</summary>
    private void CleanUp()
    {
        try
        {
            HashSet<string> used;
            lock (_gate)
                used = _data.Boards.SelectMany(b => b.Pads).SelectMany(p => p.Takes.Select(t => t.File).Append(p.Image)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(AppPaths.SoundsDir).Concat(Directory.GetFiles(AppPaths.ImagesDir)))
            {
                if (file.EndsWith(".unused"))
                {
                    if (!File.Exists(file[..^7])) File.Delete(file);
                    continue;
                }
                string mark = file + ".unused";
                if (used.Contains(Path.GetFileName(file))) File.Delete(mark);
                else if (!File.Exists(mark)) File.WriteAllText(mark, "");
                else if (DateTime.UtcNow - File.GetLastWriteTimeUtc(mark) > TimeSpan.FromDays(30))
                {
                    File.Delete(file);
                    File.Delete(mark);
                }
            }
        }
        catch (Exception ex) { Log.Warn($"Cleaning up old sounds failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        _saver.Dispose();
        SaveNow();
    }
}
