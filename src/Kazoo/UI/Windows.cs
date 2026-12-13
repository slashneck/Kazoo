using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kazoo.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Kazoo.UI;

/// <summary>
/// A window that shows one of Kazoo's own pages and answers its requests as JSON. Locked down: no other page can be
/// loaded, and every popup is blocked.
/// </summary>
public abstract class PageWindow : Form
{
    private const string AppHost = "app.kazoo", ImageHost = "images.kazoo";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static Task<CoreWebView2Environment>? _environment;

    private readonly string _page;
    protected readonly App App;
    protected readonly WebView2 Web = new() { Dock = DockStyle.Fill };
    protected bool Ready { get; private set; }

    protected PageWindow(App app, string page)
    {
        App = app;
        _page = page;
        Icon = AppAssets.AppIcon();
        Text = "Kazoo";
        BackColor = Background;
        Web.DefaultBackgroundColor = Background;
        Controls.Add(Web);
    }

    protected bool Light => App.Settings.Theme == "light" || App.Settings.Theme == "system" && SystemIsLight();
    protected Color Background => Light ? Color.FromArgb(244, 241, 234) : Color.FromArgb(14, 13, 12);

    private static bool SystemIsLight()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 1;
    }

    protected void ApplyTitleBar()
    {
        int dark = Light ? 0 : 1, color = Background.R | Background.G << 8 | Background.B << 16;
        DwmSetWindowAttribute(Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        DwmSetWindowAttribute(Handle, 35 /* DWMWA_CAPTION_COLOR */, ref color, sizeof(int));
        BackColor = Web.DefaultBackgroundColor = Background;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBar();
    }

    private static Task<CoreWebView2Environment> CreateEnvironment()
    {
        string args = "--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync --no-pings " +
                      "--disable-features=msSmartScreenProtection,Translate,SpareRendererForSitePerProcess";
#if DEBUG
        // Development only: lets UI tests drive the page. Never part of a release.
        if (Environment.GetEnvironmentVariable("KAZOO_CDP_PORT") is { Length: > 0 } port)
            args += $" --remote-debugging-address=127.0.0.1 --remote-debugging-port={port}";
#endif
        return CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.LocalDataDir, "webview"), new CoreWebView2EnvironmentOptions(args));
    }

    protected async Task Open()
    {
        try
        {
            _environment ??= CreateEnvironment();
            await Web.EnsureCoreWebView2Async(await _environment);
        }
        catch (Exception ex)
        {
            _environment = null;
            Log.Error("The window couldn't start", ex);
            MessageBox.Show(this, $"Kazoo's window couldn't start:\n{ex.Message}\n\nIt needs the Microsoft WebView2 Runtime. Your hotkeys keep working.", "Kazoo",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
            return;
        }
        if (IsDisposed) return;
        var core = Web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsReputationCheckingRequired = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
#endif
        core.SetVirtualHostNameToFolderMapping(AppHost, AppPaths.WebRoot, CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping(ImageHost, AppPaths.ImagesDir, CoreWebView2HostResourceAccessKind.Allow);
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith($"https://{AppHost}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += OnMessage;
        core.Navigate($"https://{AppHost}/{_page}");
        Ready = true;
    }

    public virtual void Tell(string name, object? data)
    {
        if (name == "settings") ApplyTitleBar();
        if (!Ready || IsDisposed) return;
        try { Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { @event = name, data }, Json)); }
        catch (InvalidOperationException) { } // closing
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        int id = 0;
        object? result = null;
        string? error = null;
        try
        {
            var message = JsonNode.Parse(e.WebMessageAsJson)!;
            id = message["id"]?.GetValue<int>() ?? 0;
            var files = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).Where(f => f.Length > 0).ToList() ?? new List<string>();
            result = await App.Dispatch(this, message["method"]?.GetValue<string>() ?? "", message["params"] as JsonObject ?? new JsonObject(), files);
        }
        catch (Exception ex)
        {
            error = ex is InvalidOperationException ? ex.Message : "Something went wrong. The log has the details.";
            Log.Warn($"A request failed: {ex}");
        }
        if (IsDisposed || id == 0) return;
        Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, result, error }, Json));
    }

    [DllImport("dwmapi.dll")] protected static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

/// <summary>The soundboard. Disposed when closed, so the page only takes memory while you look at it.</summary>
public sealed class MainWindow : PageWindow
{
    private readonly System.Windows.Forms.Timer _frames = new() { Interval = 30 };

    public MainWindow(App app) : base(app, "index.html")
    {
        double k = DeviceDpi / 96.0;
        MinimumSize = new Size((int)(860 * k), (int)(600 * k));
        Size = new Size((int)(1240 * k), (int)(800 * k));
        StartPosition = FormStartPosition.CenterScreen;
        if (app.Settings.Window is [int x, int y, int w, int h, int max] && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(x + 60, y, 200, 40))))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
            if (max == 1) WindowState = FormWindowState.Maximized;
        }
        _frames.Tick += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized) Tell("frame", App.Frame());
        };
        Load += async (_, _) =>
        {
            await Open();
            _frames.Start();
        };
        FormClosing += (_, _) =>
        {
            _frames.Stop();
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            App.RememberWindow(new[] { b.X, b.Y, b.Width, b.Height, WindowState == FormWindowState.Maximized ? 1 : 0 });
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _frames.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The small search box that opens over whatever you're doing. Type a few letters, press Enter, back to the game.</summary>
public sealed class QuickWindow : PageWindow
{
    private IntPtr _before;
    private bool _opened;

    public QuickWindow(App app) : base(app, "quick.html")
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Deactivate += (_, _) => Dismiss(restoreFocus: false);
        _ = Handle;
        _opened = true;
        _ = Open();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND, Windows 11 only
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: not in Alt+Tab
            return cp;
        }
    }

    public void Toggle()
    {
        if (Visible)
        {
            Dismiss();
            return;
        }
        if (!_opened) return;
        _before = GetForegroundWindow();
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        double k = DeviceDpi / 96.0;
        Size = new Size((int)(560 * k), (int)(430 * k));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (int)(area.Height * 0.2));
        Show();
        ToFront();
        Web.Focus();
        Tell("open", null);
    }

    public void Dismiss(bool restoreFocus = true)
    {
        if (!Visible) return;
        Hide();
        if (restoreFocus && _before != IntPtr.Zero) SetForegroundWindow(_before);
    }

    /// <summary>Windows only lets the program in front hand over the focus, so this borrows its input queue for a moment.</summary>
    private void ToFront()
    {
        uint other = GetWindowThreadProcessId(_before, out _), own = GetCurrentThreadId();
        bool attached = other != 0 && other != own && AttachThreadInput(own, other, true);
        SetForegroundWindow(Handle);
        Activate();
        if (attached) AttachThreadInput(own, other, false);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
