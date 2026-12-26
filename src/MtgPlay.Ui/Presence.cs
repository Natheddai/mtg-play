namespace MtgPlay.Ui;

/// <summary>
/// Whether a window still shows the page (0.8.0, the user's ask: a closed window must not leave the program running).
/// Every page holds one /api/presence stream open. The time with none open is counted in ticks of a timer, never read
/// from a clock, so the hours a PC sleeps count for nothing. A reload opens a new stream within seconds.
/// Nothing is counted until a first page has connected.
/// 0.10.0: a page that is closed or reloaded says goodbye. A stream that ends without one (a tab the browser unloaded)
/// is a lost window: with a game in progress the program then waits much longer. A new window replaces the lost ones.
/// </summary>
public sealed class Presence
{
    private readonly object _lock = new();
    private readonly List<string> _open = new();
    private readonly HashSet<string> _gone = new(), _lost = new();
    private int _quiet;
    private bool _seen;

    public void Opened(string window = "")
    {
        lock (_lock) { _open.Add(window); _seen = true; _quiet = 0; _gone.Remove(window); _lost.Clear(); }
    }

    public void Closed(string window = "")
    {
        lock (_lock) { _open.Remove(window); if (!_open.Contains(window) && !_gone.Contains(window)) _lost.Add(window); }
    }

    /// <summary>The page said it is being closed or reloaded; this may come before or after its stream ends.</summary>
    public void Goodbye(string window) { lock (_lock) { _gone.Add(window); _lost.Remove(window); } }

    /// <summary>One tick has passed; true when enough ticks in a row had no window: <paramref name="limit"/>, or
    /// <paramref name="lostLimit"/> when a game is in progress and a window was lost without a goodbye.</summary>
    public bool Tick(int limit, int lostLimit = 0, bool inGame = false)
    {
        lock (_lock)
        {
            if (!_seen || _open.Count > 0) { _quiet = 0; return false; }
            return ++_quiet >= (inGame && _lost.Count > 0 ? Math.Max(limit, lostLimit) : limit);
        }
    }
}
