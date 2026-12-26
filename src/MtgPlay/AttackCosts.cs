using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// An attack that costs mana (508.1h: Ghostly Prison) is refused when the seat can't pay. Before declaring one, the
/// agent asks the engine's combat preview, which commits nothing, and drops costed attackers, last first, until the
/// engine calls the attack legal. With no attack cost in the request, nothing is asked.
/// </summary>
public static class AttackCosts
{
    public static ImmutableArray<AttackAssignment> Affordable(DeclareAttackersRequest r,
        ImmutableArray<AttackAssignment> attacks, PlayerSeat me) =>
        Affordable(r, attacks, a => me.PreviewCombat(Proposal(r.PlayerIndex, a)).Legal);

    public static CombatProposal Proposal(int seat, ImmutableArray<AttackAssignment> a) =>
        new(seat, a,
            ImmutableArray<BlockAssignment>.Empty, ImmutableArray<BlockerOrderProposal>.Empty);

    public static ImmutableArray<AttackAssignment> Affordable(DeclareAttackersRequest r,
        ImmutableArray<AttackAssignment> attacks, Func<ImmutableArray<AttackAssignment>, bool> legal)
    {
        var costed = attacks.Where(a => Costs(r, a)).ToList();
        while (costed.Count > 0 && !legal(attacks))
        {
            attacks = Withdraw(r, attacks, costed[^1]);
            costed.RemoveAt(costed.Count - 1);
        }
        return attacks;
    }

    private static bool Costs(DeclareAttackersRequest r, AttackAssignment a)
    {
        var o = r.LegalAttackers.First(x => x.CreatureId == a.AttackerId);
        if (a.PlaneswalkerId is int pw)
            return o.Planeswalkers is { IsDefaultOrEmpty: false } ps && ps.Any(p => p.ObjectId == pw && p.Cost is { } c && !c.IsZero);
        if (o.AttackCosts is not { } costs || costs.IsDefaultOrEmpty) return false;
        int k = o.CanAttackPlayerIndices.IndexOf(a.DefenderPlayerIndex);
        return k >= 0 && k < costs.Length && !costs[k].IsZero;
    }

    /// <summary>The life the engine's suggested payment takes for the {W/P} symbols (2 for each not paid with
    /// white). 0 without such a symbol: no other symbol on an attack tax is paid with life.</summary>
    public static int LifeCost(AttackCostRequest r)
    {
        int symbols = r.Cost.HybridSymbols.Count(s => s.Item1.Trim('{', '}') == "W/P");
        if (symbols == 0) return 0;
        int white = r.Pool.White + r.Suggested.Sum(i => r.Options[i].Produced.White);
        return 2 * Math.Max(0, symbols - Math.Max(0, white - r.Cost.White));
    }

    /// <summary>The answer to an attack cost: the engine's suggestion (the least life, since 0.3.67), or, when that
    /// still takes the last of the payer's life, Cancel (the agent then declares again without the taxed attackers).</summary>
    public static DecisionResponse Answer(AttackCostRequest r)
    {
        int life = LifeCost(r);
        if (life > 0 && life >= r.Life && r.Cancelable) return new CancelResponse(r.RequestId, r.PlayerIndex);
        return new AttackCostResponse(r.RequestId, r.PlayerIndex, r.Suggested);
    }

    /// <summary>The attacks that cost nothing.</summary>
    public static ImmutableArray<AttackAssignment> Free(DeclareAttackersRequest r, ImmutableArray<AttackAssignment> attacks)
    {
        foreach (var a in attacks.Where(a => Costs(r, a)).ToList()) attacks = Withdraw(r, attacks, a);
        return attacks;
    }

    /// <summary>Takes a costed attack back. A creature that must attack (508.1d) goes where the engine's Suggested sends
    /// it, which is free; any other stays home.</summary>
    private static ImmutableArray<AttackAssignment> Withdraw(DeclareAttackersRequest r, ImmutableArray<AttackAssignment> attacks,
        AttackAssignment a)
    {
        int i = attacks.IndexOf(a);
        foreach (var s in r.Suggested ?? ImmutableArray<AttackAssignment>.Empty)
            if (s.AttackerId == a.AttackerId && !s.Equals(a)) return attacks.SetItem(i, s);
        return attacks.RemoveAt(i);
    }

    /// <summary>
    /// What the engine requires of an attack (PlayerApi 1.26.0-1.29.0): a creature that must attack (508.1d; goad) goes to
    /// one of its players or planeswalkers, else where Suggested sends it; too few of a MustAttackTogether group means
    /// Suggested as a whole; no planeswalker gets more than its MaxAttackers (508.1c). With none of these asked, the
    /// attacks come back unchanged.
    /// </summary>
    public static ImmutableArray<AttackAssignment> Obey(DeclareAttackersRequest r, ImmutableArray<AttackAssignment> attacks)
    {
        var suggested = r.Suggested ?? ImmutableArray<AttackAssignment>.Empty;
        foreach (var o in r.LegalAttackers)
        {
            if (o.MustAttack is not { } must || must.IsDefaultOrEmpty) continue;
            var mine = attacks.Where(a => a.AttackerId == o.CreatureId).ToList();
            bool ok = mine.Count == 1 && (mine[0].PlaneswalkerId is int pw
                ? o.MustAttackPlaneswalkers is { IsDefaultOrEmpty: false } ps && ps.Contains(pw)
                : must.Contains(mine[0].DefenderPlayerIndex));
            if (ok) continue;
            attacks = attacks.RemoveAll(a => a.AttackerId == o.CreatureId)
                .AddRange(suggested.Where(s => s.AttackerId == o.CreatureId));
        }
        if (r.MustAttackTogether is { } t && attacks.Count(a => t.Creatures.Contains(a.AttackerId)) < t.Count) return suggested;
        var room = new Dictionary<int, int>();
        foreach (var o in r.LegalAttackers)
            if (o.Planeswalkers is { IsDefaultOrEmpty: false } ps)
                foreach (var p in ps)
                    if (p.MaxAttackers is int max) room[p.ObjectId] = max;
        foreach (var a in attacks.ToList())
        {
            if (a.PlaneswalkerId is not int pw || !room.TryGetValue(pw, out int left)) continue;
            if (left > 0) room[pw] = left - 1;
            else attacks = Withdraw(r, attacks, a);
        }
        return attacks;
    }
}
