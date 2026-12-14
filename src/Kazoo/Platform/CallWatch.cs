using Kazoo.Core;

namespace Kazoo.Platform;

/// <summary>
/// Notices when you join or leave a call: Discord opens the virtual mic for a call and closes it afterwards. Its mic test
/// looks the same.
/// </summary>
internal sealed class CallWatch : IDisposable
{
    // Discord opens the mic a moment before the others can hear anything, and closes it right when you leave
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(0.7), LeaveSettle = TimeSpan.FromSeconds(0.15);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2); // a hiccup isn't joining again
    private static readonly string[] Programs = { "Discord", "Vesktop", "Vencord", "Legcord" };

    private readonly Func<IEnumerable<string>> _listeners;
    private readonly Func<bool> _wanted;
    private readonly System.Threading.Timer _timer;
    private bool? _inCall;
    private DateTime? _changing;
    private DateTime _left = DateTime.MinValue;
    private int _busy;

    public event Action? Joined, Left;

    public CallWatch(Func<IEnumerable<string>> listeners, Func<bool> wanted)
    {
        _listeners = listeners;
        _wanted = wanted;
        _timer = new System.Threading.Timer(_ => Look(), null, 3000, 200);
    }

    private void Look()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (!_wanted())
            {
                _inCall = null;
                return;
            }
            bool now = _listeners().Any(name => Programs.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)));
            _inCall ??= now; // already in a call when Kazoo started
            if (now == _inCall)
            {
                _changing = null;
                return;
            }
            _changing ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _changing < (now ? Settle : LeaveSettle)) return;
            _inCall = now;
            _changing = null;
            if (!now)
            {
                _left = DateTime.UtcNow;
                Left?.Invoke();
            }
            else if (DateTime.UtcNow - _left > Pause) Joined?.Invoke();
        }
        catch (Exception ex) { Log.Warn($"Watching for calls failed: {ex.Message}"); }
        finally { _busy = 0; }
    }

    public void Dispose() => _timer.Dispose();
}
