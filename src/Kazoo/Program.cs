using Kazoo.Core;
using Kazoo.Platform;
using Kazoo.UI;

namespace Kazoo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length >= 3 && args[0] == "--apply-update") return Updater.ApplyUpdate(args[1], int.TryParse(args[2], out int oldPid) ? oldPid : 0);
        if (args.Length > 0 && args[0] == "--uninstall") return Installation.Uninstall();
#if DEBUG
        if (args.Length > 1 && args[0] == "--test-audio") return SelfTest.Run(args[1]);
        if (args.Length > 2 && args[0] == "--test-quality") return SelfTest.Quality(args[1], args[2]);
        if (args.Length > 1 && args[0] == "--test-switch") return SelfTest.Switch(args[1]);
        if (args.Length > 2 && args[0] == "--test-call") return SelfTest.Call(args[1], int.Parse(args[2]));
        if (args.Length > 2 && args[0] == "--test-files") return SelfTest.Files(args[1], args[2]);
        if (args.Length > 1 && args[0] == "--test-cable-remove") return SelfTest.RemoveCable(args[1]);
        if (args.Length > 1 && args[0] == "--test-cable") return SelfTest.Cable(args[1], args.Contains("install"));
        if (args.Length > 2 && args[0] == "--test-devices") return SelfTest.Devices(args[1], args[2]);
#endif

        using var mutex = new Mutex(true, @"Local\Kazoo-SingleInstance" + AppPaths.InstanceSuffix, out bool isFirst);
        if (!isFirst)
        {
            // Already running: bring that one to the front instead
            try { EventWaitHandle.OpenExisting(@"Local\Kazoo-Show" + AppPaths.InstanceSuffix).Set(); } catch { }
            return 0;
        }

        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("UI thread exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Fatal exception", e.ExceptionObject as Exception);
            App.Current?.RestoreMic(); // otherwise nobody in the call hears you anymore
        };

        Log.Info($"Kazoo {Updater.Current} starting");
        Updater.CleanUp();
        using var app = new App(background: args.Contains("--background") || args.Contains("--updated"));
        Application.Run(app);
        Log.Info("Kazoo closed");
        return 0;
    }
}
