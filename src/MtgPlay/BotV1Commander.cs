using MtgEngine;

namespace MtgPlay;

/// <summary>Commander damage (CR 903.10a: 21 combat damage from the same commander), docs/BOT_V1.md §20. Read from the
/// seat's own view, one total per commander: two commanders' damage is never added together.</summary>
public sealed partial class BotV1Core
{
    private const int LethalCommanderDamage = 21;

    /// <summary>What <paramref name="seat"/> has taken from this commander so far; 0 for anything that is no commander.</summary>
    private int CommanderTaken(int seat, PermanentView p) => p.CommanderKey is int k && !_view.Seats[seat].CommanderDamageTaken.IsDefaultOrEmpty
        ? _view.Seats[seat].CommanderDamageTaken.Where(d => d.CommanderKey == k).Select(d => d.Amount).Aggregate(0, (a, b) => Total(new[] { a, b })) : 0;

    private static int CombatHit(PermanentView p) => Math.Max(0, Hit(p.Power, p.Keywords));

    /// <summary>The engine holds each of its numbers at ±1,000,000,000 (D120); sums of them are held there too.</summary>
    private const int Cap = 1_000_000_000;

    private static int Total(IEnumerable<int> values) => (int)Math.Clamp(values.Sum(x => (long)x), -Cap, Cap);

    /// <summary>What another player's commander is worth on top of its value: the square of the total it would reach
    /// against bot v1 with its next hit (at most 21), over 40. Under 7 that is nothing; 14 is 4, 21 is 11.</summary>
    public int CommanderThreat(PermanentView p)
    {
        if (p.CommanderKey == null || p.Controller == _seat) return 0;
        int total = Math.Min(LethalCommanderDamage, CommanderTaken(_seat, p) + CombatHit(p));
        return total * total / 40;
    }

    /// <summary>§5 removal: the permanent's value, a commander ranking higher as its damage nears 21.</summary>
    private int ThreatValue(PermanentView p) => PermanentValue(p) + CommanderThreat(p);
}
