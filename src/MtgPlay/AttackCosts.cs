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
}
