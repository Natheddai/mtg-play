using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// random-1: the milestone-2 yardstick. Every answer is drawn from the deciding seat's own stream
/// (AgentContext.Rng), with integer probabilities (Chance(p) = NextInt(100) &lt; p). The draw order of each rule is
/// written next to it; nothing here reads another seat's hidden information (P2).
/// </summary>
public sealed class RandomAgent : IAgent
{
    public const string AgentName = "random-1";
    public string Name => AgentName;
    public string Version => "1.0.1";
    public string? Profile => null;

    public const int KeepPercent = 70;        // Mulligan
    public const int PassPercent = 35;        // Priority
    public const int KeepTargetsPercent = 25; // ChooseCopyTargets: empty
    public const int YesPercent = 75;         // OptionalEffect, CommanderZoneChoice
    public const int AttackPercent = 50;      // DeclareAttackers, per attacker
    public const int BlockPercent = 50;       // DeclareBlockers, per blocker
    public const int MenaceRetries = 5;

    public DecisionResponse Decide(DecisionRequest request, AgentContext ctx)
    {
        var rng = ctx.Rng;
        int id = request.RequestId, p = request.PlayerIndex;
        switch (request)
        {
            case MulliganRequest r:
                // Draws: none when MulligansTaken >= 2 (always keep); else one Chance(70).
                return new MulliganResponse(id, p, r.MulligansTaken >= 2 || rng.Chance(KeepPercent));

            case BottomCardsRequest r:
                // Draws: Subset(hand, CountToBottom).
                return new BottomCardsResponse(id, p, rng.Subset(r.HandCardIds, r.CountToBottom).ToImmutableArray());

            case DiscardRequest r:
                // Draws: Subset(hand, CountToDiscard).
                return new DiscardResponse(id, p, rng.Subset(r.HandCardIds, r.CountToDiscard).ToImmutableArray());

            case PriorityActionRequest r:
                return Priority(r, ctx);

            case TargetSelectionRequest r:
                // Draws: one NextInt(options).
                return new TargetSelectionResponse(id, p, ImmutableArray.Create(PickTarget(r.Options, rng)));

            case AbilityTargetsRequest r:
                return new AbilityTargetsResponse(id, p, ImmutableArray.Create(PickTarget(r.Options, rng)));

            case ManaPaymentRequest:
                // No draws: auto-pay.
                return new ManaPaymentResponse(id, p, null!);

            case AbilityCostChoiceRequest r:
                return new AbilityCostChoiceResponse(id, p, rng.NextInt(r.Options.Length));

            case AbilityManaPaymentRequest r:
                return new AbilityManaPaymentResponse(id, p, rng.NextInt(r.Options.Length));

            case ManaChoiceRequest r:
                return new ManaChoiceResponse(id, p, rng.NextInt(r.Options.Length));

            case TriggerOrderRequest r:
                // Draws: Permutation (n-1 draws).
                return new TriggerOrderResponse(id, p, rng.Permutation(r.TriggerIds).ToImmutableArray());

            case ReplacementOrderRequest r:
                return new ReplacementOrderResponse(id, p, rng.Permutation(r.CandidateReplacementIds).ToImmutableArray());

            case OrderBlockersRequest r:
                return new OrderBlockersResponse(id, p, rng.Permutation(r.BlockerIds).ToImmutableArray());

            case ChooseCopyTargetsRequest r:
            {
                // Draws: Chance(25) → empty (keep the old targets); else Subset(options, k) with
                // k = the copied card's TargetsRequired, capped at the number of options.
                if (rng.Chance(KeepTargetsPercent))
                    return new ChooseCopyTargetsResponse(id, p, ImmutableArray<Target>.Empty);
                int k = Math.Min(ctx.Access.TargetsRequired(r.CopiedDefinitionId), r.Options.Length);
                var picks = rng.Subset(r.Options, k).Select(o => new Target(o.Type, o.Id)).ToImmutableArray();
                return new ChooseCopyTargetsResponse(id, p, picks);
            }

            case OptionalEffectRequest:
                return new OptionalEffectResponse(id, p, rng.Chance(YesPercent));

            case CommanderZoneChoiceRequest:
                return new CommanderZoneChoiceResponse(id, p, rng.Chance(YesPercent));

            case SearchLibraryRequest r:
            {
                // Draws: count = Min + NextInt(Max - Min + 1), then Subset(Eligible, count).
                // Max is capped at Eligible.Length (and Min at the cap) so the subset exists.
                int max = Math.Min(r.Max, r.Eligible.Length);
                int min = Math.Min(Math.Max(r.Min, 0), max);
                int count = min + rng.NextInt(max - min + 1);
                return new SearchLibraryResponse(id, p, rng.Subset(r.Eligible, count).ToImmutableArray());
            }

            case ArrangeLibraryTopRequest r:
                return new ArrangeLibraryTopResponse(id, p, rng.Permutation(r.Cards).ToImmutableArray());

            case AssignFoundCardsRequest r:
                return new AssignFoundCardsResponse(id, p, rng.Permutation(r.Cards).ToImmutableArray());

            case DeclareAttackersRequest r:
            {
                // Draws, per legal attacker in request order that has >= 1 legal player:
                // Chance(50); if it attacks, NextInt(players).
                var list = ImmutableArray.CreateBuilder<AttackAssignment>();
                foreach (var a in r.LegalAttackers)
                {
                    if (a.CanAttackPlayerIndices.IsDefaultOrEmpty) continue;
                    if (!rng.Chance(AttackPercent)) continue;
                    int who = a.CanAttackPlayerIndices[rng.NextInt(a.CanAttackPlayerIndices.Length)];
                    list.Add(new AttackAssignment(a.CreatureId, who));
                }
                return new DeclareAttackersResponse(id, p, list.ToImmutable());
            }

            case DeclareBlockersRequest r:
            {
                // Draws, per legal blocker in request order that has >= 1 legal attacker:
                // Chance(50); if it blocks, NextInt(attackers).
                var list = ImmutableArray.CreateBuilder<BlockAssignment>();
                foreach (var b in r.LegalBlockers)
                {
                    if (b.CanBlockAttackerIds.IsDefaultOrEmpty) continue;
                    if (!rng.Chance(BlockPercent)) continue;
                    int att = b.CanBlockAttackerIds[rng.NextInt(b.CanBlockAttackerIds.Length)];
                    list.Add(new BlockAssignment(b.CreatureId, att));
                }
                return new DeclareBlockersResponse(id, p, list.ToImmutable());
            }

            default:
                throw new UnknownRequestKind(request.Kind ?? request.GetType().Name);
        }
    }

    private static Target PickTarget(ImmutableArray<TargetOption> options, SplitMix64 rng)
    {
        var o = options[rng.NextInt(options.Length)];
        return new Target(o.Type, o.Id);
    }

    private DecisionResponse Priority(PriorityActionRequest r, AgentContext ctx)
    {
        // Candidates, in the engine's listed order: every non-Pass action, except casts the seat's pool cannot pay
        // and, while any permanent on the battlefield has ward, casts that need targets.
        // Draws: none when no non-Pass candidate; else Chance(35) → Pass; else NextInt(candidates).
        bool ward = false, wardChecked = false;
        var cands = new List<AvailableAction>();
        foreach (var a in r.Available)
        {
            if (a.Type == PriorityActionType.Pass) continue;
            if (a.Type is PriorityActionType.CastSpell or PriorityActionType.CastAdventure)
            {
                if (!ctx.Access.CanPay(a)) continue;
                if (ctx.Access.CastNeedsTargets(a))
                {
                    if (!wardChecked) { ward = ctx.Access.AnyWardOnBattlefield(); wardChecked = true; }
                    if (ward) continue;
                }
            }
            cands.Add(a);
        }
        if (cands.Count == 0 || ctx.Rng.Chance(PassPercent))
            return new PriorityActionResponse(r.RequestId, r.PlayerIndex, PriorityActionType.Pass, 0, 0);
        var pick = cands[ctx.Rng.NextInt(cands.Count)];
        return new PriorityActionResponse(r.RequestId, r.PlayerIndex, pick.Type, pick.CardObjectId, pick.AbilityIndex);
    }

    public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx)
    {
        // Only the menace rule of DeclareBlockers has a follow-up. Attempts 1..5: add one more blocker to a
        // lone-blocked menace attacker (draws: NextInt(such attackers), then NextInt(free blockers that can block
        // it)); if none can be added, or after 5 attempts, submit no blocks.
        if (request is not DeclareBlockersRequest r || rejected is not DeclareBlockersResponse prev) return null;
        if (reason.IndexOf("menace", StringComparison.OrdinalIgnoreCase) < 0) return null;
        var empty = new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<BlockAssignment>.Empty);
        if (prev.Assignments.IsDefaultOrEmpty) return null; // no blocks already rejected: nothing left to try
        if (attempt > MenaceRetries) return empty;

        var used = new HashSet<int>(prev.Assignments.Select(a => a.BlockerId));
        var lone = prev.Assignments.GroupBy(a => a.AttackerId).Where(g => g.Count() == 1).Select(g => g.Key)
            .Where(ctx.Access.HasMenace).OrderBy(x => x).ToList();
        var fixable = lone.Where(att => r.LegalBlockers.Any(b => !used.Contains(b.CreatureId) && b.CanBlockAttackerIds.Contains(att))).ToList();
        if (fixable.Count == 0) return empty;
        int target = fixable[ctx.Rng.NextInt(fixable.Count)];
        var free = r.LegalBlockers.Where(b => !used.Contains(b.CreatureId) && b.CanBlockAttackerIds.Contains(target)).ToList();
        var add = free[ctx.Rng.NextInt(free.Count)];
        return new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, prev.Assignments.Add(new BlockAssignment(add.CreatureId, target)));
    }
}
