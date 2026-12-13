namespace Kazoo.Core;

/// <summary>Tiny local log file (%AppData%\Kazoo\kazoo.log), rotated at 1 MB. Never leaves the PC.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1024 * 1024;

    public static string FilePath => Path.Combine(AppPaths.DataDir, "kazoo.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
            catch { } // logging must never get in the way of a sound
        }
    }
}

public static class AppPaths
{
    /// <summary>KAZOO_DATA_DIR gives a test run its own library, settings and single-instance lock.</summary>
    private static readonly string? TestRoot = Environment.GetEnvironmentVariable("KAZOO_DATA_DIR") is { Length: > 0 } d ? Path.GetFullPath(d) : null;

    public static bool IsIsolatedTestRun => TestRoot != null;
    public static string InstanceSuffix => IsIsolatedTestRun ? "-isolated-test" : "";

    public static string DataDir { get; } = Ensure(TestRoot is { } t ? Path.Combine(t, "Roaming")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kazoo"));

    /// <summary>Machine-local data (WebView2 profile, update downloads), kept out of the roaming profile.</summary>
    public static string LocalDataDir { get; } = Ensure(TestRoot is { } t ? Path.Combine(t, "Local")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kazoo"));

    public static string SoundsDir { get; } = Ensure(Path.Combine(DataDir, "sounds"));
    public static string ImagesDir { get; } = Ensure(Path.Combine(DataDir, "images"));
    public static string WebRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot");
    public static string StarterDir => Path.Combine(AppContext.BaseDirectory, "Starter");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class SafeFile
{
    /// <summary>Writes next to the file and swaps it in, so a crash or power cut never leaves half a library behind.</summary>
    public static void WriteAllText(string path, string text)
    {
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
        else File.Move(temp, path);
    }
}
