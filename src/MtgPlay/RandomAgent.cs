using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// The random decision table shared by random-1 and random-2 (ruling PLAY-2026-12-04-slice1 §2). Every answer is drawn
/// from the deciding seat's own stream (AgentContext.Rng), with integer probabilities (Chance(p) = NextInt(100) &lt; p).
/// The draw order of each rule is written next to it. Reads come only from the request and the seat's handle
/// (<see cref="SeatReads"/>): what that seat may know (P2).
/// </summary>
public abstract class RandomTable : IAgent
{
    public abstract string Name { get; }
    public abstract string Version { get; }
    public string? Profile => null;

    public const int KeepPercent = 70;        // Mulligan
    public const int PassPercent = 35;        // Priority
    public const int KeepTargetsPercent = 25; // ChooseCopyTargets: empty
    public const int YesPercent = 75;         // OptionalEffect, CommanderZoneChoice
    public const int AttackPercent = 50;      // DeclareAttackers, per attacker
    public const int BlockPercent = 50;       // DeclareBlockers, per blocker
    public const int MenaceRetries = 5;

    private int _noTaxTurn = -1;   // the turn in which an attack cost was cancelled
    private static int TurnOf(AgentContext ctx) => ctx.Me?.View().TurnNumber ?? 0;   // no seat in a constructed test
    private readonly HashSet<(int Turn, int Source, int Card)> _freeTried = new();

    /// <summary>The priority rule: the one place random-1 and random-2 differ.</summary>
    protected abstract DecisionResponse Priority(PriorityActionRequest r, AgentContext ctx);

    /// <summary>An answer the agent's own state gives before the table (random-2: the mana plan it is following).</summary>
    protected virtual DecisionResponse? Intercept(DecisionRequest request, AgentContext ctx) => null;

    public DecisionResponse Decide(DecisionRequest request, AgentContext ctx)
    {
        if (Intercept(request, ctx) is DecisionResponse planned) return planned;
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

            // Play 0.3.0 (ruling ENGINE-2026-12-19-e6dc897-review, "Next ruling" 3): the requests of PlayerApi 1.6.0-1.9.0.
            case ScryRequest r:
            {
                // 701.22a. Draws: one Chance(50) per card, top card first; both piles keep library order.
                var top = ImmutableArray.CreateBuilder<int>();
                var bottom = ImmutableArray.CreateBuilder<int>();
                foreach (var c in r.Cards) (rng.Chance(50) ? top : bottom).Add(c);
                return new ScryResponse(id, p, top.ToImmutable(), bottom.ToImmutable());
            }

            case AttackCostRequest r:
            {
                // 508.1h-j: no draws; the engine's plan, with mana in place of life where sources are left.
                var paid = AttackCosts.Answer(r);
                if (paid is CancelResponse) _noTaxTurn = TurnOf(ctx);
                return paid;
            }

            // Play 0.5.0: the requests of PlayerApi 1.10.0-1.16.0.
            case LibraryLookRequest r:
            {
                // 701.20e. Draws: NextInt for how many to take, Subset of the eligible; then, when allowed, one
                // Chance(50) per card not taken.
                // With Groups (1.18.0) no draw for the cards: one from each group, as many as that allows.
                int most = Math.Min(r.MaxTake, r.Eligible.Length);
                var take = r.Groups is { } groups ? CastRequests.FromGroups(groups, r.MaxTake)
                    : rng.Subset(r.Eligible, Math.Max(r.Least, rng.NextInt(most + 1))).ToImmutableArray();
                var yard = r.MayGraveyard ? r.Cards.Where(c => !take.Contains(c) && rng.Chance(50)).ToImmutableArray() : ImmutableArray<int>.Empty;
                return new LibraryLookResponse(id, p, take, yard);
            }

            // Play 0.6.0: the requests of PlayerApi 1.17.0-1.22.0.
            case ChooseModesRequest r:
            {
                // 700.2. Draws: one NextInt for how many modes, then Subset of the legal ones.
                var legal = CastRequests.LegalModes(r);
                int low = Math.Min(r.Least, legal.Count), high = Math.Min(r.Most, legal.Count);
                return new ChooseModesResponse(id, p, rng.Subset(legal.ToImmutableArray(), low + rng.NextInt(high - low + 1)).ToImmutableArray());
            }

            case GiftRequest r:
            {
                // 702.174. Draws: one NextInt over the opponents and "no gift".
                int k = rng.NextInt(r.Opponents.Length + 1);
                return new GiftResponse(id, p, k < r.Opponents.Length ? r.Opponents[k] : null);
            }

            case ChooseXRequest r:
                // 107.3a. Draws: one NextInt from Least to Most.
                return new ChooseXResponse(id, p, r.Least + rng.NextInt(r.Most - r.Least + 1));

            case ChooseManaMixRequest r:
            {
                // 106.1. Draws: one NextInt over the colours for each mana.
                var counts = new int[r.Colors.Length];
                for (int k = 0; k < r.Amount; k++) counts[rng.NextInt(r.Colors.Length)]++;
                return new ChooseManaMixResponse(id, p, r.Colors.Select((c, i) => new ManaAmount(c, counts[i])).Where(m => m.Count > 0).ToImmutableArray());
            }

            case FreeCastRequest r:
            {
                // Draws: one NextInt over the cards not yet tried and "nothing". A cancel asks again (§4q), so each
                // card is tried once a turn for one source.
                int turn = TurnOf(ctx);
                var open = Enumerable.Range(0, r.Options.Length)
                    .Where(i => !_freeTried.Contains((turn, r.SourceObjectId, r.Options[i].CardObjectId))).ToList();
                int k = rng.NextInt(open.Count + 1);
                if (k == open.Count) return new FreeCastResponse(id, p, null);
                _freeTried.Add((turn, r.SourceObjectId, r.Options[open[k]].CardObjectId));
                return new FreeCastResponse(id, p, open[k]);
            }

            case ChooseWordRequest r:
                return new ChooseWordResponse(id, p, r.Options[rng.NextInt(r.Options.Length)]);

            case AlternativeCostRequest r:
            {
                // 118.9. Draws: one NextInt over the affordable options.
                var can = Enumerable.Range(0, r.Options.Length).Where(i => r.Options[i].Affordable).ToList();
                return new AlternativeCostResponse(id, p, can[rng.NextInt(can.Count)]);
            }

            case ProliferateRequest r:
                // 701.34a. Draws: one Chance(50) per permanent, then per player.
                return new ProliferateResponse(id, p, r.Permanents.Where(_ => rng.Chance(50)).ToImmutableArray(),
                    r.Players.Where(_ => rng.Chance(50)).ToImmutableArray());

            case ChooseSourceRequest r:
                return new ChooseSourceResponse(id, p, r.Options[rng.NextInt(r.Options.Length)]);

            case ChooseObjectsRequest r:
            {
                // Draws: with a Min below Count (PlayerApi 1.29.0), NextInt for how many; then Subset.
                int least = r.Min ?? r.Count;
                int n = least < r.Count ? least + rng.NextInt(r.Count - least + 1) : r.Count;
                return new ChooseObjectsResponse(id, p, rng.Subset(r.Options, n).ToImmutableArray());
            }

            case TargetSelectionRequest r when r.Min != null || r.Max != null:
                return new TargetSelectionResponse(id, p, PickTargets(r.Options, r.Min, r.Max, rng));

            case AbilityTargetsRequest r when r.Min != null || r.Max != null:
                return new AbilityTargetsResponse(id, p, PickTargets(r.Options, r.Min, r.Max, rng));

            case DeclareBlockersRequest r when r.MustObey > 0 && r.Suggested != null:
                // 509.1c: no draws, the engine's declaration that obeys the requirements.
                return new DeclareBlockersResponse(id, p, r.Suggested.Value);

            case TargetSelectionRequest r:
                // Draws: one NextInt over the options, or over those without a ward cost when the request lists both
                // (1.2.0, ruling PLAY-2026-12-12-repin-0.3.39 §6 item 4).
                return new TargetSelectionResponse(id, p, ImmutableArray.Create(PickTarget(r.Options, rng)));

            case AbilityTargetsRequest r:
                return new AbilityTargetsResponse(id, p, ImmutableArray.Create(PickTarget(r.Options, rng)));

            case ManaPaymentRequest:
                // No draws: auto-pay.
                return new ManaPaymentResponse(id, p, null!);

            case ManaSourcesRequest r:
                // PlayerApi 1.1.0 (CR 601.2g, 605.3a; ruling PLAY-2026-12-10-repin-0.3.34 §2): no draws, the engine's plan.
                return CastRequests.Suggested(r);

            case AbilityCostChoiceRequest r:
                return new AbilityCostChoiceResponse(id, p, rng.NextInt(r.Options.Length));

            case AbilityManaPaymentRequest r:
                return new AbilityManaPaymentResponse(id, p, rng.NextInt(r.Options.Length));

            case ManaChoiceRequest r:
                // Draws: one NextInt over the listed options, or, for a set of combinations (PlayerApi 1.2.0: Options
                // empty, OptionIndex picks one combination), one NextInt over Combinations.
                return new ManaChoiceResponse(id, p, rng.NextInt(ChoiceCount(r)));

            case EntryChoiceRequest r:
            {
                // PlayerApi 1.2.0 (614.12a): draws: one NextInt over Options, plus one slot for "none" when AllowNone.
                int k = rng.NextInt(r.Options.Length + (r.AllowNone ? 1 : 0));
                return new EntryChoiceResponse(id, p, k < r.Options.Length ? r.Options[k] : NoneChoice);
            }

            case LoopAnswerRequest:
                // 733.2b: accept the proposed loop as it is, the plainest answer; no draw.
                return new LoopAnswerResponse(id, p);

            case TriggerOrderRequest r:
                // Draws: Permutation (n-1 draws).
                return new TriggerOrderResponse(id, p, rng.Permutation(r.TriggerIds).ToImmutableArray());

            case ReplacementOrderRequest r:
                return new ReplacementOrderResponse(id, p, rng.Permutation(r.CandidateReplacementIds).ToImmutableArray());

            case OrderBlockersRequest r:
                return new OrderBlockersResponse(id, p, rng.Permutation(r.BlockerIds).ToImmutableArray());

            case ChooseCopyTargetsRequest r:
            {
                // Draws: Chance(25) → empty (keep the old targets); else, with the present targets given (PlayerApi
                // 1.33.0), one NextInt for the place to change and one NextInt over the options not yet targeted
                // (none: keep all); else Subset(options, k) with k = the number of targets the copied spell has on the
                // stack (SeatReads.CopyTargetCount), capped at the number of options.
                if (rng.Chance(KeepTargetsPercent))
                    return new ChooseCopyTargetsResponse(id, p, ImmutableArray<Target>.Empty);
                if (r.Current is { } now)
                {
                    // Place by place: every other target is named again, which keeps it.
                    int place = rng.NextInt(now.Length);
                    var others = r.Options.Select(o => new Target(o.Type, o.Id)).Where(t => !now.Contains(t)).ToList();
                    return new ChooseCopyTargetsResponse(id, p, others.Count == 0
                        ? ImmutableArray<Target>.Empty : now.SetItem(place, others[rng.NextInt(others.Count)]));
                }
                int k = Math.Min(r.Count ?? SeatReads.CopyTargetCount(ctx.Me.View(), r.SourceStackId), r.Options.Length);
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
                // Draws, per legal attacker in request order that has >= 1 legal player or planeswalker:
                // Chance(50); if it attacks, NextInt(players, then planeswalkers). Then what the engine requires
                // (goad, MaxAttackers), with no further draw.
                var list = ImmutableArray.CreateBuilder<AttackAssignment>();
                foreach (var a in r.LegalAttackers)
                {
                    int players = a.CanAttackPlayerIndices.IsDefaultOrEmpty ? 0 : a.CanAttackPlayerIndices.Length;
                    var walkers = a.Planeswalkers is { IsDefaultOrEmpty: false } w ? w : ImmutableArray<AttackablePlaneswalker>.Empty;
                    if (players + walkers.Length == 0) continue;
                    if (!rng.Chance(AttackPercent)) continue;
                    int who = rng.NextInt(players + walkers.Length);
                    list.Add(who < players ? new AttackAssignment(a.CreatureId, a.CanAttackPlayerIndices[who])
                        : new AttackAssignment(a.CreatureId, walkers[who - players].Defender) { PlaneswalkerId = walkers[who - players].ObjectId });
                }
                var attacks = AttackCosts.Obey(r, list.ToImmutable());
                if (_noTaxTurn == TurnOf(ctx)) attacks = AttackCosts.Free(r, attacks);
                return new DeclareAttackersResponse(id, p, AttackCosts.Affordable(r, attacks, ctx.Me));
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

    /// <summary>The answer to an <see cref="EntryChoiceRequest"/> that chooses nothing (its AllowNone slot).</summary>
    public const string NoneChoice = "none";

    /// <summary>How many answers a mana choice lists: its colours, or its combinations when it lists no colour.</summary>
    public static int ChoiceCount(ManaChoiceRequest r) =>
        r.Options.IsDefaultOrEmpty && r.Combinations is { IsDefault: false } c ? c.Length : r.Options.Length;

    /// <summary>A target count between Min and Max (601.2c): draws NextInt for the count, then Subset.</summary>
    internal static ImmutableArray<Target> PickTargets(ImmutableArray<TargetOption> options, int? min, int? max, SplitMix64 rng)
    {
        int hi = Math.Min(max ?? min ?? 1, options.Length);
        int lo = Math.Min(min ?? 1, hi);
        int k = lo + rng.NextInt(hi - lo + 1);
        return rng.Subset(options, k).Select(o => new Target(o.Type, o.Id)).ToImmutableArray();
    }

    private static Target PickTarget(ImmutableArray<TargetOption> options, SplitMix64 rng)
    {
        var pool = Preferred(options);
        var o = pool[rng.NextInt(pool.Count)];
        return new Target(o.Type, o.Id);
    }

    /// <summary>
    /// 1.2.0 (§6 item 4): the options without a ward cost (TargetOption.WardCost null) when the request lists both kinds,
    /// else every option. A ward cost the agent may not pay is how a target gets refused, so it tries the others first.
    /// With no warded option (no card in the pinned decks has ward) this is the whole list and the draws are 1.1.0's.
    /// </summary>
    private static List<TargetOption> Preferred(ImmutableArray<TargetOption> options)
    {
        var free = options.Where(o => o.WardCost == null).ToList();
        return free.Count > 0 && free.Count < options.Length ? free : options.ToList();
    }

    // The refused-target follow-up (1.2.0): the request it belongs to and the option indices still to try, in order.
    private int _retryRequest = -1;
    private readonly Queue<int> _retryOrder = new();

    private static ImmutableArray<TargetOption> TargetOptions(DecisionRequest r) => r switch
    {
        TargetSelectionRequest t => t.Options,
        AbilityTargetsRequest a => a.Options,
        _ => default,
    };

    private static Target? FirstTarget(DecisionResponse x) => x switch
    {
        TargetSelectionResponse t when !t.Targets.IsDefaultOrEmpty => t.Targets[0],
        AbilityTargetsResponse a when !a.Targets.IsDefaultOrEmpty => a.Targets[0],
        _ => null,
    };

    /// <summary>
    /// 1.2.0 (ruling PLAY-2026-12-12-repin-0.3.39 §6 item 4, engine 0.3.40 refuses a target that makes the cast
    /// unpayable): after a refused target answer, the other options are tried in random order (draws, on the first
    /// refusal only: Permutation over the other options, then those without a ward cost moved first, order kept); once
    /// every option is refused, a cancelable request gets a CancelResponse (PlayerApi 1.4.0, 734.1) and any other one
    /// no follow-up (P5: agentError).
    /// </summary>
    private DecisionResponse? TargetFollowUp(DecisionRequest r, DecisionResponse rejected, int attempt, SplitMix64 rng)
    {
        var options = TargetOptions(r);
        if (options.IsDefaultOrEmpty) return null;
        if (attempt == 1 || _retryRequest != r.RequestId)
        {
            _retryRequest = r.RequestId;
            _retryOrder.Clear();
            var refused = FirstTarget(rejected);
            var others = Enumerable.Range(0, options.Length)
                .Where(i => refused is not Target t || options[i].Type != t.Type || options[i].Id != t.Id).ToList();
            var order = rng.Permutation(others);
            foreach (var i in order.Where(i => options[i].WardCost == null)) _retryOrder.Enqueue(i);
            foreach (var i in order.Where(i => options[i].WardCost != null)) _retryOrder.Enqueue(i);
        }
        if (_retryOrder.Count == 0)
        {
            _retryRequest = -1;
            return r.Cancelable ? new CancelResponse(r.RequestId, r.PlayerIndex) : null;
        }
        var o = options[_retryOrder.Dequeue()];
        var pick = ImmutableArray.Create(new Target(o.Type, o.Id));
        return r is TargetSelectionRequest
            ? new TargetSelectionResponse(r.RequestId, r.PlayerIndex, pick)
            : new AbilityTargetsResponse(r.RequestId, r.PlayerIndex, pick);
    }

    /// <summary>
    /// The shared priority draw: Pass when no non-Pass candidate; else Chance(35) → Pass; else NextInt(candidates).
    /// Returns null for Pass, else the chosen candidate.
    /// </summary>
    protected static AvailableAction? Draw(List<AvailableAction> nonPass, SplitMix64 rng)
    {
        if (nonPass.Count == 0 || rng.Chance(PassPercent)) return null;
        return nonPass[rng.NextInt(nonPass.Count)];
    }

    protected static PriorityActionResponse Submit(PriorityActionRequest r, PriorityActionType type, int objectId, int abilityIndex) =>
        new(r.RequestId, r.PlayerIndex, type, objectId, abilityIndex);

    protected static PriorityActionResponse PassResponse(PriorityActionRequest r) =>
        Submit(r, PriorityActionType.Pass, 0, 0);

    protected static bool IsCast(AvailableAction a) =>
        a.Type is PriorityActionType.CastSpell or PriorityActionType.CastAdventure;

    public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx)
    {
        if (request is TargetSelectionRequest or AbilityTargetsRequest
            && rejected is TargetSelectionResponse or AbilityTargetsResponse)
            return TargetFollowUp(request, rejected, attempt, ctx.Rng);
        // Refused new targets of a copy (e.g. one for each opponent): keep the old ones, which is an empty answer.
        if (request is ChooseCopyTargetsRequest c && rejected is ChooseCopyTargetsResponse { Targets.IsDefaultOrEmpty: false } && attempt == 1)
            return new ChooseCopyTargetsResponse(c.RequestId, c.PlayerIndex, ImmutableArray<Target>.Empty);
        // R-13 (engine 0.3.88): an attack group's count is of free attackers only, so a declaration that pays to attack
        // can be refused; the engine's Suggested is legal. Only where the request has such a group (else P5).
        if (request is DeclareAttackersRequest { MustAttackTogether: not null, Suggested: { } legal } a && rejected is DeclareAttackersResponse && attempt == 1)
            return new DeclareAttackersResponse(a.RequestId, a.PlayerIndex, legal);
        // The menace rule of DeclareBlockers (and, 1.2.0, the refused target above). Attempts 1..5: add one more blocker to a
        // lone-blocked menace attacker (draws: NextInt(such attackers), then NextInt(free blockers that can block
        // it)); if none can be added, or after 5 attempts, submit no blocks.
        if (request is not DeclareBlockersRequest r || rejected is not DeclareBlockersResponse prev) return null;
        if (reason.IndexOf("menace", StringComparison.OrdinalIgnoreCase) < 0) return null;
        var empty = new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<BlockAssignment>.Empty);
        if (prev.Assignments.IsDefaultOrEmpty) return null; // no blocks already rejected: nothing left to try
        if (attempt > MenaceRetries) return empty;

        var view = ctx.Me.View();
        var used = new HashSet<int>(prev.Assignments.Select(a => a.BlockerId));
        var lone = prev.Assignments.GroupBy(a => a.AttackerId).Where(g => g.Count() == 1).Select(g => g.Key)
            .Where(att => SeatReads.HasMenace(view, att)).OrderBy(x => x).ToList();
        var fixable = lone.Where(att => r.LegalBlockers.Any(b => !used.Contains(b.CreatureId) && b.CanBlockAttackerIds.Contains(att))).ToList();
        if (fixable.Count == 0) return empty;
        int target = fixable[ctx.Rng.NextInt(fixable.Count)];
        var free = r.LegalBlockers.Where(b => !used.Contains(b.CreatureId) && b.CanBlockAttackerIds.Contains(target)).ToList();
        var add = free[ctx.Rng.NextInt(free.Count)];
        return new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, prev.Assignments.Add(new BlockAssignment(add.CreatureId, target)));
    }
}

/// <summary>
/// random-1: the milestone-2 baseline. Priority candidates, in the engine's listed order: every non-Pass action the
/// seat can pay now (AvailableAction.Payable), except, while any permanent on the battlefield has a ward cost, casts
/// (see <see cref="SeatReads.AnyWard"/> for why every cast, not only targeted ones).
/// </summary>
public sealed class RandomAgent : RandomTable
{
    public const string AgentName = "random-1";
    public override string Name => AgentName;
    public override string Version => "1.10.0";

    protected override DecisionResponse Priority(PriorityActionRequest r, AgentContext ctx)
    {
        // Draws: none when no non-Pass candidate; else Chance(35) → Pass; else NextInt(candidates).
        bool? ward = null;
        var cands = new List<AvailableAction>();
        foreach (var a in r.Available)
        {
            if (a.Type == PriorityActionType.Pass) continue;
            if (!a.Payable) continue;
            if (IsCast(a) && (ward ??= SeatReads.AnyWard(ctx.Me.View()))) continue;
            cands.Add(a);
        }
        var pick = Draw(cands, ctx.Rng);
        return pick == null ? PassResponse(r) : Submit(r, pick.Type, pick.CardObjectId, pick.AbilityIndex);
    }
}

/// <summary>
/// Reads of what the seat may know, from its <see cref="PlayerView"/> only (P2). The engine's player surface 1.0.0
/// says nothing about how many targets a card needs, so:
///  - the ward guard cannot tell a targeted cast from an untargeted one: while any permanent on the battlefield has a
///    ward cost, every cast is excluded (a superset of "targeted casts"; no card in the pinned decks has ward);
///  - ChooseCopyTargets takes the number of targets of the copied spell on the stack (the request's SourceStackId),
///    not the card's TargetsRequired.
/// </summary>
public static class SeatReads
{
    public static bool AnyWard(PlayerView view) => view.Battlefield.Any(p => p.WardCost != null);

    public static bool HasMenace(PlayerView view, int objectId) =>
        view.Battlefield.Any(p => p.ObjectId == objectId && p.Keywords.Any(k => string.Equals(k, "menace", StringComparison.OrdinalIgnoreCase)));

    public static int CopyTargetCount(PlayerView view, int sourceStackId)
    {
        foreach (var s in view.Stack)
            if (s.StackId == sourceStackId) return s.Targets.IsDefault ? 0 : s.Targets.Length;
        return 0;
    }
}
