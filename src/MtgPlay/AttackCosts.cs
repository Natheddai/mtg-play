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
            attacks = attacks.Remove(costed[^1]);
            costed.RemoveAt(costed.Count - 1);
        }
        return attacks;
    }

    private static bool Costs(DeclareAttackersRequest r, AttackAssignment a)
    {
        var o = r.LegalAttackers.First(x => x.CreatureId == a.AttackerId);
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
    public static ImmutableArray<AttackAssignment> Free(DeclareAttackersRequest r, ImmutableArray<AttackAssignment> attacks) =>
        attacks.Where(a => !Costs(r, a)).ToImmutableArray();
}
