using System.Diagnostics;
using Microsoft.Win32;
using Kazoo.Core;
using Kazoo.UI;

namespace Kazoo.Platform;

/// <summary>
/// The per-user install the setup creates: the "Installed apps" entry and uninstalling.
/// Uninstalling removes the program and the virtual mic it installed. Sounds, boards and settings stay on the PC.
/// </summary>
public static class Installation
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Kazoo";

    public static void RefreshUninstallEntry(string installDir)
    {
        if (AppPaths.IsIsolatedTestRun) return; // test runs never touch the real "Installed apps" list
        try
        {
            string exe = Path.Combine(installDir, "Kazoo.exe");
            long kb = new DirectoryInfo(installDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024;
            using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
            key.SetValue("DisplayName", "Kazoo");
            key.SetValue("DisplayVersion", Updater.Current.ToString());
            key.SetValue("Publisher", "Kazoo");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("InstallLocation", installDir);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            key.SetValue("URLInfoAbout", Updater.RepoUrl);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, kb), RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't update the uninstall entry: {ex.Message}");
        }
    }

    public static int Uninstall()
    {
        string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (!File.Exists(Path.Combine(installDir, Updater.ManifestName)))
        {
            DarkDialog.Ask("Nothing to uninstall", "This copy of Kazoo wasn't installed by the setup, so you can simply delete its folder.", "OK", null);
            return 1;
        }
        bool ownCable = CableSetup.IsOurs(Settings.Load());
        if (!DarkDialog.Ask("Uninstall Kazoo?",
                (ownCable ? "Kazoo and its virtual mic are removed from this PC. Windows asks for permission to remove the mic. " : "Kazoo is removed from this PC. ") +
                "Your sounds and settings stay in case you come back.",
                "Uninstall"))
            return 1;

        StopOtherInstances(installDir);
        var settings = Settings.Load();
        new MicSwitch(() => settings).Restore(); // a stopped Kazoo had no chance to
        string cable = "";
        if (ownCable)
        {
            try { cable = CableSetup.Remove(); }
            catch (Exception ex)
            {
                Log.Warn($"Removing the virtual mic failed: {ex.Message}");
                cable = "failed";
            }
            settings.OwnsCable = cable is "cancelled" or "failed"; // a later Kazoo still knows whose it is
            if (!settings.OwnsCable) settings.CableId = "";
            settings.Save();
        }
        try { Autostart.Apply(false); } catch { }
        foreach (string shortcut in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Kazoo.lnk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Kazoo.lnk"),
                 })
        {
            try { File.Delete(shortcut); } catch { }
        }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch { }

        // This exe and the libraries it has loaded can't be deleted while it runs. Those go last.
        var inUse = new List<string>();
        foreach (string rel in Updater.ReadManifest(installDir).Append(Updater.ManifestName))
        {
            string path = Path.Combine(installDir, rel);
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { inUse.Add(path); }
        }
        Updater.RemoveEmptyFolders(installDir);

        // Caches only (the WebView profile, downloads). Settings live in the roaming folder and stay.
        try { Directory.Delete(AppPaths.LocalDataDir, recursive: true); } catch { }

        DarkDialog.Ask("Kazoo is uninstalled", $"Your sounds are still in {AppPaths.DataDir}. Delete that folder if you don't want them anymore." + cable switch
        {
            "restart" => " The virtual mic disappears when you restart the PC.",
            "cancelled" or "failed" => " The virtual mic is still there. You can remove it in the Windows settings under Installed apps, it's called VBCABLE.",
            _ => "",
        }, "OK", null);

        DeleteAfterExit(installDir, inUse);
        return 0;
    }

    /// <summary>A short-lived script waits until this program has ended, then removes the rest and itself. Folders only go when they are empty.</summary>
    private static void DeleteAfterExit(string installDir, List<string> files)
    {
        static string Quote(string path) => "\"" + path.Replace("%", "%%") + "\"";
        var lines = new List<string> { "@echo off", "chcp 65001 >nul", "cd /d \"%TEMP%\"", "set tries=0", ":again", "ping 127.0.0.1 -n 2 >nul", "set /a tries+=1" };
        lines.AddRange(files.Select(f => $"del /f /q {Quote(f)} 2>nul"));
        lines.Add($"if exist {Quote(Path.Combine(installDir, "Kazoo.exe"))} if %tries% lss 20 goto again");
        lines.AddRange(files.Select(f => Path.GetDirectoryName(f)!).Append(installDir).Distinct().OrderByDescending(d => d.Length).Select(d => $"rd {Quote(d)} 2>nul"));
        lines.Add("(goto) 2>nul & del \"%~f0\"");
        string script = Path.Combine(Path.GetTempPath(), $"kazoo-uninstall-{Environment.ProcessId}.cmd");
        File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n", new System.Text.UTF8Encoding(false));
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
    }

    private static void StopOtherInstances(string installDir)
    {
        // Closing on its own first, so everything is saved and the real mic is back
        try { using (var quit = EventWaitHandle.OpenExisting(@"Local\Kazoo-Quit" + AppPaths.InstanceSuffix)) quit.Set(); } catch { }
        foreach (var proc in Process.GetProcessesByName("Kazoo"))
        {
            using (proc)
            {
                try
                {
                    if (proc.Id == Environment.ProcessId) continue;
                    string? path = proc.MainModule?.FileName;
                    if (path == null || !path.StartsWith(installDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (proc.WaitForExit(6000)) continue;
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(5000);
                }
                catch { }
            }
        }
    }
}
