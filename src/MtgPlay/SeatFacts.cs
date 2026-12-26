using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// A seat's card facts, remembered. The engine's <see cref="PlayerSeat.CardFacts"/> builds the seat's whole view to
/// answer one definition (to see that the seat knows it), which on a large battlefield takes most of the time of the
/// page's JSON and of bot-v1's decisions. The facts themselves are printed data and do not change in a game, so each is
/// asked for once per seat. A "not known to this seat" answer (null) is never remembered: it can change.
/// Ask only for a definition the seat's view or request names now.
/// </summary>
public static class SeatFacts
{
    private static readonly ConditionalWeakTable<PlayerSeat, ConcurrentDictionary<string, CardFactsView>> Known = new();

    public static CardFactsView? Of(PlayerSeat seat, string definitionId)
    {
        var known = Known.GetOrCreateValue(seat);
        if (known.TryGetValue(definitionId, out var f)) return f;
        f = seat.CardFacts(definitionId);
        if (f != null) known[definitionId] = f;
        return f;
    }

    public static Func<string, CardFactsView?> For(PlayerSeat seat) => d => Of(seat, d);
}
