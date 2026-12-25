namespace MtgPlay.Ui;

/// <summary>
/// Whether a window still shows the page (0.8.0, the user's ask: a closed window must not leave the program running).
/// Every page holds one /api/presence stream open. The time with none open is counted in ticks of a timer, never read
/// from a clock, so the hours a PC sleeps count for nothing. A reload opens a new stream within seconds.
/// Nothing is counted until a first page has connected.
/// </summary>
public sealed class Presence
{
    private readonly object _lock = new();
    private int _open, _quiet;
    private bool _seen;

    public void Opened() { lock (_lock) { _open++; _seen = true; _quiet = 0; } }
    public void Closed() { lock (_lock) _open--; }

    /// <summary>One tick has passed; true when <paramref name="limit"/> ticks in a row had no window.</summary>
    public bool Tick(int limit)
    {
        lock (_lock)
        {
            if (!_seen || _open > 0) { _quiet = 0; return false; }
            return ++_quiet >= limit;
        }
    }
}
