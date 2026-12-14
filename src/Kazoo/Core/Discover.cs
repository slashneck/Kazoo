using System.Net;
using System.Text.Json;
using Kazoo.Audio;
using Kazoo.Platform;

namespace Kazoo.Core;

/// <summary>Where a sound from Discover came from and what its maker asks for.</summary>
public sealed class Credit
{
    public string By { get; set; } = "";
    public string License { get; set; } = "";
    public string Page { get; set; } = "";
}

public sealed record FoundSound(string Id, string Title, double Seconds, Credit Credit, bool Added);

/// <summary>
/// Looks for free sounds and songs with Openverse, the open search for Creative Commons works. Only works that may be
/// used anywhere and changed are shown, so trimming them and playing them in a stream is fine. Nothing is asked before
/// somebody opens Discover and looks for something.
/// </summary>
public sealed class Discover : IDisposable
{
    private const string Api = "https://api.openverse.org/v1/audio/";
    private const int PageSize = 20; // the most Openverse gives without an account
    private const int LastPage = 12; // and it stops at 240 results
    private static readonly string[] Hosts = { "freesound.org", "jamendo.com" };
    private static string Folder => Path.Combine(AppPaths.LocalDataDir, "discover");

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private readonly Dictionary<string, (FoundSound Sound, string Url)> _known = new();
    private readonly Dictionary<string, (DateTime At, List<string> Ids, bool More)> _searches = new();
    private readonly Dictionary<string, IncomingSound> _files = new();
    private readonly HashSet<string> _added = new();
    private readonly object _gate = new();

    /// <summary>How much of a sound is here, 0 to 1.</summary>
    public event Action<string, double>? Progress;

    public Discover()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Kazoo/{Updater.Current}");
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch { } // what was only listened to last time
    }

    public async Task<object> Search(string text, bool songs, int page)
    {
        text = Library.Short(text, 100, "");
        page = Math.Clamp(page, 1, LastPage);
        if (text.Length == 0) return new { sounds = Array.Empty<FoundSound>(), more = false };
        string key = $"{text.ToLowerInvariant()}|{songs}|{page}";
        lock (_gate)
            if (_searches.TryGetValue(key, out var old) && DateTime.UtcNow - old.At < TimeSpan.FromMinutes(30)) return Result(old.Ids, old.More);

        string url = $"{Api}?q={Uri.EscapeDataString(text)}&source={(songs ? "jamendo" : "freesound")}&license_type=commercial,modification&page_size={PageSize}&page={page}";
        using var answer = await Get(url, "Openverse", HttpCompletionOption.ResponseContentRead, default);
        using var doc = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        bool more = page < LastPage && doc.RootElement.TryGetProperty("page_count", out var pages) && pages.GetInt32() > page;
        var ids = new List<string>();
        lock (_gate)
        {
            foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                double seconds = r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() / 1000 : 0;
                string id = Text("id"), file = Text("url");
                if (Text("license") == "sampling+" || !Guid.TryParse(id, out _) || seconds is <= 0 or > Clip.MaxSeconds || !IsKnownSite(file)) continue;
                var credit = Clean(new Credit { By = WebUtility.HtmlDecode(Text("creator")), License = LicenseName(Text("license"), Text("license_version")), Page = Text("foreign_landing_url") })!;
                _known[id] = (new FoundSound(id, Title(Text("title")), Math.Round(seconds, 1), credit, false), file);
                ids.Add(id);
            }
            _searches[key] = (DateTime.UtcNow, ids, more);
            return Result(ids, more);
        }
    }

    private object Result(List<string> ids, bool more) => new { sounds = ids.Select(id => _known[id].Sound with { Added = _added.Contains(id) }).ToList(), more };

    /// <summary>Starts getting a sound, or returns the one that is already here or on its way.</summary>
    public (FoundSound Sound, IncomingSound File) Load(string id, bool keep = false)
    {
        lock (_gate)
        {
            if (!_known.TryGetValue(id, out var known)) throw new InvalidOperationException("Search for that sound again");
            if (!_files.TryGetValue(id, out var file) || file.File.IsFaulted || file.File.IsCanceled)
                _files[id] = file = new IncomingSound(known.Sound.Seconds, Path.Combine(Folder, $"{id}-{Library.NewId()}.mp3"), // both sites hand out MP3
                    stop => Get(known.Url, "The sound", HttpCompletionOption.ResponseHeadersRead, stop), p => Progress?.Invoke(id, p));
            file.Keep |= keep;
            return (known.Sound, file);
        }
    }

    /// <summary>Nobody listens anymore. A half finished download only goes on when the sound is being added.</summary>
    public void Forget(string id)
    {
        lock (_gate)
        {
            if (!_files.TryGetValue(id, out var file) || file.Keep) return;
            _files.Remove(id); // also frees the decoded sound, songs are big
            file.Cancel();
        }
    }

    /// <summary>Copies a sound onto a board, with a note of who made it.</summary>
    public async Task<Pad> Add(Library library, string board, string id)
    {
        var (sound, file) = Load(id, keep: true);
        string path = await file.File;
        var take = await Task.Run(() => Library.ImportTake(path));
        var pad = library.AddPad(board, sound.Title, take);
        library.Change(_ =>
        {
            pad.Credit = sound.Credit;
            if (sound.Seconds > 30) pad.Mode = "toggle"; // nobody wants a song to start over on the second press
        });
        lock (_gate)
        {
            _added.Add(id);
            file.Keep = false;
        }
        return pad;
    }

    private async Task<HttpResponseMessage> Get(string url, string what, HttpCompletionOption until, CancellationToken stop)
    {
        HttpResponseMessage answer;
        try { answer = await _http.GetAsync(url, until, stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"{what} couldn't be reached. Check your connection and try again.", ex);
        }
        if (answer.IsSuccessStatusCode) return answer;
        var code = answer.StatusCode;
        answer.Dispose();
        Log.Warn($"{new Uri(url).Host} answered {(int)code}");
        throw new InvalidOperationException(code == HttpStatusCode.TooManyRequests
            ? "That was a lot of searching. Openverse needs a break, so try again later."
            : $"{what} isn't available right now. Try again later.");
    }

    private static bool IsKnownSite(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && Hosts.Any(h => u.Host == h || u.Host.EndsWith("." + h, StringComparison.Ordinal));

    /// <summary>Credits also come in with packs from other people, so a link only stays when it leads to a known site.</summary>
    public static Credit? Clean(Credit? c) => c == null ? null : new Credit
    {
        By = Library.Short(c.By, 80, "Unknown"),
        License = Library.Short(c.License, 30, ""),
        Page = IsKnownSite(c.Page) ? c.Page : "",
    };

    private static string LicenseName(string license, string version) => license switch
    {
        "cc0" => "CC0",
        "pdm" => "Public domain",
        _ => $"CC {license.ToUpperInvariant()} {version}".Trim(),
    };

    /// <summary>Many titles on Freesound are file names.</summary>
    private static string Title(string title)
    {
        title = WebUtility.HtmlDecode(title);
        string ext = Path.GetExtension(title).ToLowerInvariant();
        if (Library.AudioTypes.Contains(ext) || ext is ".aif" or ".aiff") title = title[..^ext.Length];
        title = title.Replace('_', ' ').Trim();
        return title.Length == 0 ? "Sound" : Library.Short(char.ToUpperInvariant(title[0]) + title[1..], 60, "Sound");
    }

    public void Dispose() => _http.Dispose();
}
