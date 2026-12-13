using System.Runtime.InteropServices;
using System.Text;
using Kazoo.Core;

namespace Kazoo.Platform;

/// <summary>
/// Global hotkeys through low-level keyboard and mouse hooks on their own thread. They work in games, don't take the key
/// away from other programs and know when a key is let go. The hooks are set again every 30 s because Windows silently
/// drops hooks that ever respond too slowly.
/// </summary>
public sealed class Hotkeys : IDisposable
{
    /// <summary>Marks the key presses Kazoo makes itself (push to talk) so they never trigger anything here.</summary>
    internal static readonly IntPtr OwnInput = new(0x4B5A00);

    private sealed record Binding(Hotkey Keys, string Action, bool WorksPaused);

    private readonly HookProc _keyboardProc, _mouseProc; // keep the delegates alive
    private IntPtr _keyboard, _mouse;
    private uint _threadId;
    private volatile Binding[] _bindings = Array.Empty<Binding>();
    private volatile bool _wantMouse;
    private readonly HashSet<int> _held = new();
    private readonly Dictionary<int, string> _fired = new();
    private Action<Hotkey?>? _capture;
    private readonly object _captureGate = new();

    public bool Paused { get; set; }

    /// <summary>Raised on the thread pool with the action of the hotkey.</summary>
    public event Action<string>? Pressed, Released;

    public Hotkeys()
    {
        _keyboardProc = OnKeyboard;
        _mouseProc = OnMouse;
        new Thread(Run) { IsBackground = true, Name = "hotkeys", Priority = ThreadPriority.Highest }.Start();
    }

    public void Set(IEnumerable<(Hotkey? Keys, string Action, bool WorksPaused)> hotkeys)
    {
        // The combination with the most modifiers wins, so Ctrl+F1 and F1 can both be used
        _bindings = hotkeys.Where(h => h.Keys is { Key: > 0 }).Select(h => new Binding(h.Keys!, h.Action, h.WorksPaused))
            .OrderByDescending(b => (b.Keys.Ctrl ? 1 : 0) + (b.Keys.Alt ? 1 : 0) + (b.Keys.Shift ? 1 : 0) + (b.Keys.Win ? 1 : 0)).ToArray();
        _wantMouse = _bindings.Any(b => b.Keys.Key is >= 4 and <= 6);
        Refresh();
    }

    /// <summary>Hands the next key combination to the callback instead of playing anything. Escape gives null.</summary>
    public void Capture(Action<Hotkey?>? done)
    {
        lock (_captureGate) _capture = done;
        Refresh();
    }

    private void Refresh()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_APP, IntPtr.Zero, IntPtr.Zero);
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        Install();
        SetTimer(IntPtr.Zero, IntPtr.Zero, 30_000, IntPtr.Zero);
        while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message is WM_TIMER or WM_APP) Install();
            DispatchMessage(ref msg);
        }
        if (_keyboard != IntPtr.Zero) UnhookWindowsHookEx(_keyboard);
        if (_mouse != IntPtr.Zero) UnhookWindowsHookEx(_mouse);
    }

    private void Install()
    {
        Replace(ref _keyboard, WH_KEYBOARD_LL, _keyboardProc, true);
        bool capturing;
        lock (_captureGate) capturing = _capture != null;
        Replace(ref _mouse, WH_MOUSE_LL, _mouseProc, _wantMouse || capturing); // only while a mouse button is in use
    }

    private static void Replace(ref IntPtr hook, int kind, HookProc proc, bool wanted)
    {
        IntPtr fresh = wanted ? SetWindowsHookEx(kind, proc, GetModuleHandle(null), 0) : IntPtr.Zero;
        if (wanted && fresh == IntPtr.Zero)
        {
            Log.Warn($"Setting the hotkey hook failed: {Marshal.GetLastWin32Error()}");
            return;
        }
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        hook = fresh;
    }

    private IntPtr OnKeyboard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != OwnInput)
            {
                int vk = Numpad((int)info.vkCode, (info.flags & 1) != 0);
                bool down = (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN;
                if (Handle(vk, (int)info.scanCode, (info.flags & 1) != 0, down)) return 1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (int)wParam is WM_MBUTTONDOWN or WM_MBUTTONUP or WM_XBUTTONDOWN or WM_XBUTTONUP)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int button = (int)wParam is WM_MBUTTONDOWN or WM_MBUTTONUP ? 4 : 4 + (int)(info.mouseData >> 16);
            if (info.dwExtraInfo != OwnInput && Handle(button, 0, false, (int)wParam is WM_MBUTTONDOWN or WM_XBUTTONDOWN)) return 1;
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>
    /// With Shift held or Num Lock off, Windows reports numpad keys as arrows, End and so on. The real ones carry the
    /// extended flag, so the numpad can be told apart and keeps working while you sprint.
    /// </summary>
    private static int Numpad(int vk, bool extended) => extended ? vk : (Keys)vk switch
    {
        Keys.Insert => (int)Keys.NumPad0, Keys.End => (int)Keys.NumPad1, Keys.Down => (int)Keys.NumPad2, Keys.PageDown => (int)Keys.NumPad3,
        Keys.Left => (int)Keys.NumPad4, Keys.Clear => (int)Keys.NumPad5, Keys.Right => (int)Keys.NumPad6, Keys.Home => (int)Keys.NumPad7,
        Keys.Up => (int)Keys.NumPad8, Keys.PageUp => (int)Keys.NumPad9, Keys.Delete => (int)Keys.Decimal, _ => vk,
    };

    private static bool IsModifier(int vk) => (Keys)vk is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or Keys.ShiftKey or Keys.LShiftKey
        or Keys.RShiftKey or Keys.Menu or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

    /// <returns>True to keep the key from everybody else, which only happens while a hotkey is being picked.</returns>
    internal bool Handle(int vk, int scan, bool extended, bool down)
    {
        if (!down)
        {
            _held.Remove(vk);
            if (_fired.Remove(vk, out string? action)) ThreadPool.QueueUserWorkItem(_ => Released?.Invoke(action));
            return false;
        }
        if (!_held.Add(vk)) return false; // auto-repeat

        Action<Hotkey?>? capture;
        lock (_captureGate) capture = _capture;
        if (capture != null)
        {
            if (IsModifier(vk)) return false;
            lock (_captureGate) _capture = null;
            var picked = vk == (int)Keys.Escape ? null : Label(new Hotkey { Key = vk, Ctrl = Down(Keys.ControlKey), Alt = Down(Keys.Menu), Shift = Down(Keys.ShiftKey), Win = Win() }, scan, extended);
            ThreadPool.QueueUserWorkItem(_ => capture(picked));
            return true;
        }

        foreach (var b in _bindings)
        {
            if (b.Keys.Key != vk || Paused && !b.WorksPaused) continue;
            // Extra modifiers are fine: people hold Shift or Ctrl all the time in games
            if (b.Keys.Ctrl && !Down(Keys.ControlKey) || b.Keys.Alt && !Down(Keys.Menu) || b.Keys.Shift && !Down(Keys.ShiftKey) || b.Keys.Win && !Win()) continue;
            _fired[vk] = b.Action;
            ThreadPool.QueueUserWorkItem(_ => Pressed?.Invoke(b.Action));
            break;
        }
        return false;
    }

    private static bool Win() => Down(Keys.LWin) || Down(Keys.RWin);
    internal static bool Down(Keys k) => (GetAsyncKeyState((int)k) & 0x8000) != 0;
    public bool IsHeld(int vk) => _held.Contains(vk);

    private static Hotkey Label(Hotkey k, int scan, bool extended)
    {
        string key = (Keys)k.Key switch
        {
            Keys.MButton => "Middle click", Keys.XButton1 => "Mouse 4", Keys.XButton2 => "Mouse 5",
            >= Keys.NumPad0 and <= Keys.NumPad9 => $"Num {k.Key - (int)Keys.NumPad0}",
            Keys.Add => "Num +", Keys.Subtract => "Num -", Keys.Multiply => "Num *", Keys.Divide => "Num /", Keys.Decimal => "Num .",
            Keys.Space => "Space", Keys.Return => extended ? "Num Enter" : "Enter", Keys.Tab => "Tab", Keys.Back => "Backspace", Keys.CapsLock => "Caps Lock",
            Keys.Up => "Up", Keys.Down => "Down", Keys.Left => "Left", Keys.Right => "Right", Keys.Home => "Home", Keys.End => "End",
            Keys.PageUp => "Page Up", Keys.PageDown => "Page Down", Keys.Insert => "Insert", Keys.Delete => "Delete", Keys.Pause => "Pause",
            Keys.PrintScreen => "Print Screen", Keys.Scroll => "Scroll Lock", Keys.NumLock => "Num Lock", Keys.Apps => "Menu",
            Keys.MediaPlayPause => "Play/Pause", Keys.MediaNextTrack => "Next track", Keys.MediaPreviousTrack => "Previous track", Keys.MediaStop => "Media stop",
            _ => KeyName(scan, extended),
        };
        if (key.Length == 0) key = ((Keys)k.Key).ToString();
        return k with { Label = (k.Ctrl ? "Ctrl+" : "") + (k.Alt ? "Alt+" : "") + (k.Shift ? "Shift+" : "") + (k.Win ? "Win+" : "") + key };
    }

    /// <summary>The key as it's printed on this keyboard's layout.</summary>
    private static string KeyName(int scan, bool extended)
    {
        var text = new StringBuilder(64);
        return GetKeyNameText(scan << 16 | (extended ? 1 << 24 : 0), text, text.Capacity) > 0 ? text.ToString() : "";
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const int WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
    private const int WM_TIMER = 0x113, WM_QUIT = 0x12, WM_APP = 0x8000;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr fn);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameText(int lParam, StringBuilder text, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}

/// <summary>Holds Discord's push to talk key down while a sound plays, and lets go a moment after the last one.</summary>
public sealed class PushToTalk : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<int, bool> _heldByYou;
    private int _down;

    public PushToTalk(Func<int, bool> heldByYou) => _heldByYou = heldByYou;

    public void Press(Hotkey? key)
    {
        lock (_gate)
        {
            if (key is not { Key: > 0 } || _down == key.Key) return;
            Let();
            _down = key.Key;
            Send(_down, true);
        }
    }

    public void Release()
    {
        lock (_gate) Let();
    }

    private void Let()
    {
        if (_down == 0) return;
        if (!_heldByYou(_down)) Send(_down, false); // you're talking yourself, so the key stays yours
        _down = 0;
    }

    private static void Send(int vk, bool down)
    {
        var input = new INPUT();
        if (vk is >= 4 and <= 6)
        {
            input.type = 0;
            input.mouse.dwFlags = vk == 4 ? (down ? 0x20u : 0x40u) : (down ? 0x80u : 0x100u);
            input.mouse.mouseData = vk == 4 ? 0 : (uint)(vk - 4);
            input.mouse.dwExtraInfo = Hotkeys.OwnInput;
        }
        else
        {
            uint scan = MapVirtualKey((uint)vk, 4);
            input.type = 1;
            input.keyboard.wVk = (ushort)vk;
            input.keyboard.wScan = (ushort)(scan & 0xFF);
            input.keyboard.dwFlags = (down ? 0u : 2u) | ((scan & 0xFF00) != 0 ? 1u : 0);
            input.keyboard.dwExtraInfo = Hotkeys.OwnInput;
        }
        if (SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 0) Log.Warn($"Push to talk: key not sent ({Marshal.GetLastWin32Error()})");
    }

    public void Dispose() => Release();

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mouse;
        [FieldOffset(8)] public KEYBDINPUT keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
}
