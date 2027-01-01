using System.Collections.Immutable;
using System.Text.RegularExpressions;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// bot v1 (docs/BOT_V1.md, ruling PLAY-2026-12-17-bot-v1-step2a): scores the options a request lists by the profile's
/// dials and picks the highest; ties break by fixed orders (§6); it never reads <see cref="AgentContext.Rng"/>. The
/// agent only hands its seat's view, facts and the profile to <see cref="BotV1Core"/>, the pure decision core.
/// 0.9.0 (step 2a): everything but combat. 1.0.0 (ruling PLAY-2026-12-17-bot-v1-step2b): attacks and blocks by §5
/// through the engine's combat preview (PlayerApi 1.5.0), asked of its own seat. 1.1.0 (ruling
/// PLAY-2026-12-17-bot-v1-vrondiss): keep-home only when it saves bot v1 (R1); a one-shot attacker is spent either way (R2).
/// 1.12.0 (ruling PLAY-2027-01-01-resolve-all): accepts a proposed loop.
/// 1.11.0 (PR 35 review): refused new targets of a copy keep the old ones.
/// 1.10.0 (ruling PLAY-2026-12-31-screen-b-crowds): a refused attack gets the engine's suggested one (R-13).
/// 1.9.0 (ruling PLAY-2026-12-31-fixes-engine-and-replay): names a creature type its own deck has; "you may" rows match
/// by card; a commander with double strike counts both hits (it counted one).
/// 1.8.0 (ruling PLAY-2026-12-31-fixes-before-friends): commander damage in blocks, removal and attacks (§20).
/// 1.7.0 (ruling PLAY-2026-12-26-finish-303): the finished decks, a prepared copy's card target, Summon: Yojimbo's first
/// chapter. 1.6.0 (ruling PLAY-2026-12-26-crown-stack-copies): sneak, the monarch, copies of abilities (docs/BOT_V1.md §18).
/// </summary>
public sealed class BotV1Agent : IAgent, ICoverageReporter
{
    public const string AgentName = "bot-v1";
    public const string AgentVersion = "1.12.0";
    public string Name => AgentName;
    public string Version => AgentVersion;
    public string? Profile => _core.Profile.Id;

    private readonly BotV1Core _core;

    public BotV1Agent(BotProfile profile) => _core = new BotV1Core(profile);

    public BotV1Core Core => _core;
    public RoleCoverage Coverage => _core.Coverage;

    public DecisionResponse Decide(DecisionRequest request, AgentContext ctx) =>
        _core.Decide(request, ctx.Seat, ctx.Me.View(), SeatFacts.For(ctx.Me), new SeatCombatPreview(ctx.Me));

    public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx) =>
        _core.FollowUp(request, rejected, attempt);
}

/// <summary>An agent that counts the review ruling's role coverage (PLAY-2026-12-05-bot-v1-review, condition a).</summary>
public interface ICoverageReporter
{
    RoleCoverage Coverage { get; }
}

/// <summary>
/// Role coverage over the games an agent played: every <c>ActivateAbility</c> the engine offered it, which of them had
/// neither a role key nor an Equipment's equip (misses: must be zero on the pinned decks), and every target request it
/// answered for a card whose role is the default <c>spell</c> (or an activation without a key). Keys are sorted.
/// </summary>
public sealed class RoleCoverage
{
    public int ActivationsOffered;
    public int ActivationsWithoutRole;
    public int SpellTargetRequests;
    /// <summary>Combat decisions made (attacks and blocks) and preview calls asked (PreviewCombat and PreviewBlocks);
    /// previews that counted as unknown (§5); every flag kind the engine reported, counted.</summary>
    public int CombatDecisions;
    public int PreviewCalls;
    public int PreviewUnknown;
    public SortedDictionary<string, int> PreviewFlags { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> MissingKeys { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> SpellTargetKeys { get; } = new(StringComparer.Ordinal);

    public void Add(RoleCoverage o)
    {
        ActivationsOffered += o.ActivationsOffered;
        ActivationsWithoutRole += o.ActivationsWithoutRole;
        SpellTargetRequests += o.SpellTargetRequests;
        CombatDecisions += o.CombatDecisions;
        PreviewCalls += o.PreviewCalls;
        PreviewUnknown += o.PreviewUnknown;
        foreach (var (k, v) in o.PreviewFlags) PreviewFlags[k] = PreviewFlags.TryGetValue(k, out var c) ? c + v : v;
        MissingKeys.UnionWith(o.MissingKeys);
        SpellTargetKeys.UnionWith(o.SpellTargetKeys);
    }
}

/// <summary>
/// bot v1's pure decision core: a request, the seat, its <see cref="PlayerView"/> and its card facts in; an answer out.
/// Its own state is the mana plan it follows (as random-2), the own turns it has seen (for <c>rampTurns</c>), the
/// creature it chose for each equip it started, and the refused-target follow-up: all from its own requests and views.
/// </summary>
public sealed partial class BotV1Core
{
    public BotProfile Profile { get; }
    public RoleCoverage Coverage { get; } = new();

    public BotV1Core(BotProfile profile) => Profile = profile;

    // The mana plan being followed (as random-2): remaining priority actions, the step whose mana choice may come next,
    // and the priority window it belongs to.
    private readonly Queue<(PriorityActionType Type, int ObjectId, int AbilityIndex, ManaColor? Choice)> _plan = new();
    private ManaColor? _pendingChoice;
    private bool _choicePending;
    private (int Turn, TurnStep Step) _window;
    private readonly SortedSet<int> _ownTurns = new();
    private readonly Dictionary<int, int> _equipTarget = new();
    /// <summary>Equipment whose equip target was answered this turn (turn number, object id): each Equipment is equipped
    /// at most once a turn. Guards a loop seen in game seed 10: the engine offered the equip again and again while
    /// leaving the chosen creature (the commander) out of the options.</summary>
    private readonly HashSet<(int Turn, int Equipment)> _equippedThisTurn = new();
    // The definition of every permanent this seat's views have shown, by object id: a trigger whose source has left the
    // battlefield (Seven-Tail Mentor's "dies") still names its card. Read only from the seat's own views.
    private readonly Dictionary<int, string> _seenDefs = new();
    private int _retryRequest = -1;
    private readonly Queue<int> _retryOrder = new();

    public bool FollowingPlan => _plan.Count > 0 || _choicePending;

    /// <summary>The action the last own-turn priority decision picked (null: pass). When it needs mana first, the answer
    /// sent is the first mana step of its plan; this names what the plan is for (tests read it).</summary>
    public AvailableAction? Chosen { get; private set; }
    /// <summary>The number of own turns seen so far (the turn being played included).</summary>
    public int OwnTurns => _ownTurns.Count;

    private int _seat;
    private PlayerView _view = null!;
    private Func<string, CardFactsView?> _facts = null!;

    public DecisionResponse Decide(DecisionRequest request, int seat, PlayerView view, Func<string, CardFactsView?> facts,
        ICombatPreview? preview = null)
    {
        _seat = seat;
        _preview = preview ?? NoCombatPreview.Instance;
        _view = view;
        _facts = facts;
        // Own turns are counted from priority requests only: none comes before the game starts (mulligans).
        if (view.ActivePlayer == seat && request is PriorityActionRequest) _ownTurns.Add(view.TurnNumber);
        foreach (var b in view.Battlefield) _seenDefs[b.ObjectId] = b.DefinitionId;
        if (Intercept(request) is DecisionResponse planned) return planned;
        int id = request.RequestId, p = request.PlayerIndex;
        switch (request)
        {
            case MulliganRequest r:
                return new MulliganResponse(id, p, Keep(r.HandCardIds, r.MulligansTaken));
            case BottomCardsRequest r:
                return new BottomCardsResponse(id, p, BottomOrder(r.HandCardIds, r.CountToBottom).ToImmutableArray());
            case PriorityActionRequest r:
                return Priority(r);
            // 1.2.0 (ruling ENGINE-2026-12-19-e6dc897-review, "Next ruling" 3).
            case ScryRequest r:
                return Scry(r);
            case AttackCostRequest r:
                {
                var paid = AttackCosts.Answer(r);
                if (paid is CancelResponse) _noTaxTurn = _view.TurnNumber;
                return paid;
            }
            // 1.3.0 (PlayerApi 1.10.0-1.16.0, docs/BOT_V1.md §14).
            case LibraryLookRequest r when r.FaceDown:
                // Hideaway (702.75a): the card with the highest mana value.
                return new LibraryLookResponse(id, p, r.Eligible.OrderByDescending(c => ManaValue(Def(r.CardDefinitions, r.Cards.IndexOf(c))))
                    .ThenBy(c => c).Take(1).ToImmutableArray(), ImmutableArray<int>.Empty);
            case LibraryLookRequest r:
                return new LibraryLookResponse(id, p, r.Groups is { } groups ? CastRequests.FromGroups(groups, r.MaxTake)
                    : r.Eligible.Take(r.MaxTake).ToImmutableArray(), ImmutableArray<int>.Empty);
            // 1.4.0 (PlayerApi 1.17.0-1.22.0, docs/BOT_V1.md §15).
            case ChooseModesRequest r:
                // As few modes as allowed (at least one), the first legal ones.
                return new ChooseModesResponse(id, p, CastRequests.LegalModes(r).Take(Math.Clamp(1, r.Least, r.Most)).ToImmutableArray());
            case GiftRequest:
                return new GiftResponse(id, p, null);
            case ChooseXRequest r:
                return new ChooseXResponse(id, p, r.Most);
            case ChooseManaMixRequest r:
                // All of the first colour listed, which is legal (§4s).
                return new ChooseManaMixResponse(id, p, ImmutableArray.Create(new ManaAmount(r.Colors[0], r.Amount)));
            case FreeCastRequest r:
                return FreeCast(r);
            case ChooseWordRequest r:
                return new ChooseWordResponse(id, p, ChooseWord(r));
            case AlternativeCostRequest r:
                // The free cost when it is offered and payable, else the first payable one.
                // Sneak only when an attacker is worth returning (§18); it is asked only in the declare blockers step.
                return new AlternativeCostResponse(id, p, Enumerable.Range(0, r.Options.Length)
                    .OrderBy(i => r.Options[i].Affordable ? 0 : 1)
                    .ThenBy(i => r.Options[i].Kind != "sneak" ? 1 : SneakWorthIt(CardDef(r.SourceObjectId)) ? 0 : 2)
                    .ThenBy(i => r.Options[i].Kind == "free" ? 0 : 1).First());
            case ProliferateRequest r:
                // Every own permanent with a counter, and every opponent with one (poison); never itself.
                return new ProliferateResponse(id, p,
                    r.Permanents.Where(o => Permanent(o)?.Controller == seat).ToImmutableArray(),
                    r.Players.Where(x => x != seat).ToImmutableArray());
            case ChooseSourceRequest r:
                return new ChooseSourceResponse(id, p, r.Options[0]);
            case ChooseObjectsRequest r:
                return new ChooseObjectsResponse(id, p, Objects(r));
            case TargetSelectionRequest r when !OneTargetFits(r.Min, r.Max):
                return new TargetSelectionResponse(id, p, FirstTargets(r.Options, r.Min));
            case AbilityTargetsRequest r when !OneTargetFits(r.Min, r.Max):
                return new AbilityTargetsResponse(id, p, FirstTargets(r.Options, r.Min));
            case DeclareBlockersRequest r when r.MustObey > 0 && r.Suggested != null:
                return new DeclareBlockersResponse(id, p, r.Suggested.Value);
            case TargetSelectionRequest r:
                return new TargetSelectionResponse(id, p, ImmutableArray.Create(CastTarget(r)));
            case AbilityTargetsRequest r when r.Min == 0 && !WorthATarget(r):
                return new AbilityTargetsResponse(id, p, ImmutableArray<Target>.Empty);
            case AbilityTargetsRequest r:
                return new AbilityTargetsResponse(id, p, ImmutableArray.Create(AbilityTarget(r)));
            case ChooseCopyTargetsRequest r:
                return new ChooseCopyTargetsResponse(id, p, CopyTargets(r));
            case ManaPaymentRequest:
                return new ManaPaymentResponse(id, p, null!);
            case ManaSourcesRequest r:
                return CastRequests.Suggested(r);
            case AbilityCostChoiceRequest r when r.CostKind == "return":
                return new AbilityCostChoiceResponse(id, p, ReturnForSneak(r.Options));
            case AbilityCostChoiceRequest r:
                return new AbilityCostChoiceResponse(id, p, CheapestSet(r.Options));
            case AbilityManaPaymentRequest:
                return new AbilityManaPaymentResponse(id, p, 0);
            case ManaChoiceRequest:
                return new ManaChoiceResponse(id, p, 0);
            case EntryChoiceRequest r:
                // An Aura that enters without being cast (§4o) goes on a permanent of the bot's own when it can.
                var mine = r.EntryKind == "enchant" && !r.Options.IsDefaultOrEmpty
                    ? r.Options.FirstOrDefault(o => int.TryParse(o, out var oid) && Permanent(oid)?.Controller == seat) : null;
                if (r.EntryKind == "creatureType" && !r.Options.IsDefaultOrEmpty) mine = OwnType(r.Options);
                return new EntryChoiceResponse(id, p, mine ?? (r.Options.IsDefaultOrEmpty ? RandomTable.NoneChoice : r.Options[0]));
            case LoopAnswerRequest:
                // 732.2b: accept a proposed loop as it is (§24).
                return new LoopAnswerResponse(id, p);
            case TriggerOrderRequest r:
                return new TriggerOrderResponse(id, p, r.TriggerIds);
            case ReplacementOrderRequest r:
                return new ReplacementOrderResponse(id, p, r.CandidateReplacementIds);
            case OrderBlockersRequest r:
                return new OrderBlockersResponse(id, p, r.BlockerIds);
            case DiscardRequest r:
                return new DiscardResponse(id, p, r.HandCardIds.OrderBy(HandValue).ThenBy(x => x).Take(r.CountToDiscard).ToImmutableArray());
            case SearchLibraryRequest r:
                return new SearchLibraryResponse(id, p, SearchPicks(r).ToImmutableArray());
            case ArrangeLibraryTopRequest r:
                return new ArrangeLibraryTopResponse(id, p, ArrangeCheapestFirst(r.Cards, r.CardDefinitions).ToImmutableArray());
            case AssignFoundCardsRequest r:
                return new AssignFoundCardsResponse(id, p, AssignByNeed(r.Cards, r.CardDefinitions).ToImmutableArray());
            case CommanderZoneChoiceRequest:
                return new CommanderZoneChoiceResponse(id, p, true);
            case OptionalEffectRequest r:
                return new OptionalEffectResponse(id, p, OptionalAnswer(r));
            case DeclareAttackersRequest r:
                {
                var chosen = Attack(r);
                var attacks = AttackCosts.Obey(r, chosen.Assignments);
                if (_noTaxTurn == _view.TurnNumber) attacks = AttackCosts.Free(r, attacks);
                return chosen with { Assignments = AttackCosts.Affordable(r, attacks,
                    a => _preview.PreviewCombat(AttackCosts.Proposal(r.PlayerIndex, a)).Legal) };
            }
            case DeclareBlockersRequest r:
                return Block(r);
            default:
                throw new UnknownRequestKind(request.Kind ?? request.GetType().Name);
        }
    }

    /// <summary>ForPlayer (PlayerApi 1.29.0): what that player keeps, so the own best and another's worst. A choice
    /// that may be empty (Min 0): the opponents' best only, never an own permanent.</summary>
    private ImmutableArray<int> Objects(ChooseObjectsRequest r)
    {
        int Value(int o) => Permanent(o) is { } x ? PermanentValue(x) : 0;
        if (r.ForPlayer is int who)
            return (who == _seat ? r.Options.OrderByDescending(Value) : r.Options.OrderBy(Value))
                .ThenBy(o => o).Take(r.Count).ToImmutableArray();
        if (r.Min == 0)
            return r.Options.Where(o => Permanent(o) is { } x && x.Controller != _seat).OrderByDescending(Value)
                .ThenBy(o => o).Take(r.Count).ToImmutableArray();
        return r.Options.Take(r.Count).ToImmutableArray();
    }

    /// <summary>"Up to one target" (Min 0): a removal wants an opposing permanent, a protection an own creature.</summary>
    private bool WorthATarget(AbilityTargetsRequest r)
    {
        var src = Permanent(r.SourceObjectId);
        string? def = src?.DefinitionId ?? (_seenDefs.TryGetValue(r.SourceObjectId, out var seen) ? seen : null);
        var role = def == null ? null : r.TriggerId == null ? ActivationRole(r.SourceObjectId, def, r.AbilityIndex) : Profile.TriggerRole(def);
        var perms = r.Options.Where(o => o.Type == TargetType.Permanent).Select(o => Permanent(o.Id)).OfType<PermanentView>();
        return role switch
        {
            "removal" or "removalTapped" => perms.Any(x => x.Controller != _seat),
            "protect" or "boost" => perms.Any(x => x.Controller == _seat && IsCreature(x)),
            _ => !r.Options.IsEmpty,
        };
    }

    // The turn in which an attack cost was cancelled: the bot then attacks only where it costs nothing.
    private int _noTaxTurn = -1;
    // Free casts already tried from one resolving source this turn: a cancel asks the same question again (§4q).
    private readonly HashSet<(int Turn, int Source, int Card)> _freeTried = new();

    /// <summary>The free cast of the card with the highest mana value not yet tried; nothing when all were.</summary>
    private FreeCastResponse FreeCast(FreeCastRequest r)
    {
        var pick = Enumerable.Range(0, r.Options.Length)
            .Where(i => !_freeTried.Contains((_view.TurnNumber, r.SourceObjectId, r.Options[i].CardObjectId)))
            .OrderByDescending(i => r.Options[i].ManaValue).ThenBy(i => i).Cast<int?>().FirstOrDefault();
        if (pick is int k) _freeTried.Add((_view.TurnNumber, r.SourceObjectId, r.Options[k].CardObjectId));
        return new FreeCastResponse(r.RequestId, r.PlayerIndex, pick);
    }

    // bot v1 never reads its stream (§9.21): where no rule picks, it takes the first options in the engine's order.
    private static ImmutableArray<Target> FirstTargets(ImmutableArray<TargetOption> options, int? min) =>
        options.Take(min ?? 1).Select(o => new Target(o.Type, o.Id)).ToImmutableArray();

    private static bool OneTargetFits(int? min, int? max) => (min ?? 1) <= 1 && (max ?? 1) >= 1;

    /// <summary>
    /// 701.22a, ruling ENGINE-2026-12-19-e6dc897-review: keep a land while lands on the battlefield and in hand are
    /// fewer than 5; keep a nonland whose mana value is at most the lands on the battlefield + 1; bottom the rest.
    /// Kept (and bottomed) cards stay in library order.
    /// </summary>
    private ScryResponse Scry(ScryRequest r)
    {
        int onBoard = _view.Battlefield.Count(b => b.Controller == _seat && IsLand(b));
        int inHand = _view.Self.Hand.Count(h => IsLandCard(h.DefinitionId));
        var top = ImmutableArray.CreateBuilder<int>();
        var bottom = ImmutableArray.CreateBuilder<int>();
        for (int i = 0; i < r.Cards.Length; i++)
        {
            string def = r.CardDefinitions[i];
            bool keep = IsLandCard(def) ? onBoard + inHand < 5 : ManaValue(def) <= onBoard + 1;
            (keep ? top : bottom).Add(r.Cards[i]);
        }
        return new ScryResponse(r.RequestId, r.PlayerIndex, top.ToImmutable(), bottom.ToImmutable());
    }

    // ---------------------------------------------------------------- facts and values (§3b)

    private CardFactsView? Facts(string definitionId) => _facts(definitionId);
    private int ManaValue(string definitionId) => Facts(definitionId)?.ManaValue ?? 0;
    private bool IsLandCard(string definitionId) => Facts(definitionId)?.Types.Contains("Land") ?? false;
    private static bool Has(ImmutableArray<string> list, string s) =>
        !list.IsDefaultOrEmpty && list.Any(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase));
    private static bool IsCreature(PermanentView p) => Has(p.Types, "Creature");
    private static bool IsLand(PermanentView p) => Has(p.Types, "Land");
    private bool IsEquipmentCard(string definitionId) => Facts(definitionId) is { } f && Has(f.Subtypes, "Equipment");
    private PermanentView? Permanent(int objectId) => _view.Battlefield.FirstOrDefault(x => x.ObjectId == objectId);
    private bool IsOwnCommander(PermanentView p) => p.CommanderKey != null && p.Owner == _seat;

    /// <summary>§3b: a creature is worth its printed mana value, plus each attached permanent's, plus commanderValue if a
    /// commander; a token its derived power; any other permanent its printed mana value.</summary>
    public int PermanentValue(PermanentView p)
    {
        if (p.IsToken) return p.Power ?? 0;
        int v = ManaValue(p.DefinitionId);
        if (IsCreature(p))
        {
            if (!p.AttachedHere.IsDefaultOrEmpty)
                foreach (var a in p.AttachedHere) if (Permanent(a) is { } att) v += att.IsToken ? 0 : ManaValue(att.DefinitionId);
            if (p.CommanderKey != null) v += Profile.CommanderValue;
        }
        return v;
    }

    /// <summary>§3b: a card in hand is worth its mana value; a land is worth 0 when the seat has at least 6 lands between
    /// battlefield and hand, else 10.</summary>
    public int HandValue(int objectId)
    {
        var def = _view.Self.Hand.FirstOrDefault(c => c.ObjectId == objectId)?.DefinitionId;
        if (def == null) return 0;
        if (!IsLandCard(def)) return ManaValue(def);
        int lands = _view.Battlefield.Count(x => x.Controller == _seat && IsLand(x)) + _view.Self.Hand.Count(c => IsLandCard(c.DefinitionId));
        return lands >= 6 ? 0 : 10;
    }

    // ---------------------------------------------------------------- mulligan and bottom (§2, review correction 4)

    /// <summary>
    /// Counts are taken on the hand as kept (CR 103.5, 103.5c: the first mulligan is free in multiplayer): the hand
    /// after this bot's own bottoming of max(0, mulligans − 1) cards. At 7 kept: keep with keep7MinLands..keep7MaxLands
    /// lands and keep7MinSpells spells; at 6: keep6MinLands..keep6MaxLands lands; at alwaysKeepAtOrBelow or fewer: keep.
    /// </summary>
    public bool Keep(ImmutableArray<int> hand, int mulligansTaken)
    {
        int toBottom = Math.Max(0, mulligansTaken - 1);
        var bottom = new HashSet<int>(BottomOrder(hand, toBottom));
        var kept = hand.Where(x => !bottom.Contains(x)).ToList();
        if (kept.Count <= Profile.AlwaysKeepAtOrBelow) return true;
        int lands = kept.Count(x => IsLandCard(HandDef(x, hand)));
        int spells = kept.Count - lands;
        if (kept.Count >= 7)
            return lands >= Profile.Keep7MinLands && lands <= Profile.Keep7MaxLands && spells >= Profile.Keep7MinSpells;
        return lands >= Profile.Keep6MinLands && lands <= Profile.Keep6MaxLands;
    }

    private string HandDef(int objectId, ImmutableArray<int> _) =>
        _view.Self.Hand.FirstOrDefault(c => c.ObjectId == objectId)?.DefinitionId ?? "";

    /// <summary>Keep the land count nearest bottomTargetLands: a land goes back while the hand would still hold more than
    /// that many (definition id, then object id), else the spell with the highest mana value (then definition id, object
    /// id); a land when no spell is left.</summary>
    public List<int> BottomOrder(ImmutableArray<int> hand, int count)
    {
        var rest = hand.ToList();
        var result = new List<int>();
        for (int i = 0; i < count && rest.Count > 0; i++)
        {
            var lands = rest.Where(x => IsLandCard(HandDef(x, hand))).OrderBy(x => HandDef(x, hand), StringComparer.Ordinal).ThenBy(x => x).ToList();
            var spells = rest.Where(x => !IsLandCard(HandDef(x, hand)))
                .OrderByDescending(x => ManaValue(HandDef(x, hand))).ThenBy(x => HandDef(x, hand), StringComparer.Ordinal).ThenBy(x => x).ToList();
            int pick = lands.Count > Profile.BottomTargetLands || spells.Count == 0 ? lands[0] : spells[0];
            rest.Remove(pick);
            result.Add(pick);
        }
        return result;
    }

    /// <summary>An activated ability's role: its own <c>def#index</c> key; failing that, an ability given by an Equipment
    /// attached to it takes that Equipment's <c>#granted</c> key (definition id order when several are attached). The
    /// engine words a given ability as the carrier's own, so the carrier's key alone would change with who carries it.</summary>
    public string? ActivationRole(int objectId, string definitionId, int abilityIndex)
    {
        var own = Profile.AbilityRole(definitionId, abilityIndex);
        if (own != null) return own;
        var host = _view.Battlefield.FirstOrDefault(p => p.ObjectId == objectId);
        if (host == null || host.AttachedHere.IsDefaultOrEmpty) return null;
        return host.AttachedHere.Select(id => _view.Battlefield.FirstOrDefault(p => p.ObjectId == id)?.DefinitionId)
            .Where(d => d != null).OrderBy(d => d, StringComparer.Ordinal)
            .Select(d => Profile.GrantedRole(d!)).FirstOrDefault(x => x != null);
    }

    // ---------------------------------------------------------------- the priority loop (§4)

    private DecisionResponse Priority(PriorityActionRequest r)
    {
        foreach (var a in r.Available)
            // A mana ability the engine offers as ActivateAbility (IsManaAbility, PlayerApi 1.5.0; O-8) is never a choice:
            // mana comes only through plans, so it needs no role.
            if (a.Type == PriorityActionType.ActivateAbility && !a.IsManaAbility)
            {
                Coverage.ActivationsOffered++;
                if (ActivationRole(a.CardObjectId, a.DefinitionId, a.AbilityIndex) == null && !IsEquipmentCard(a.DefinitionId))
                {
                    Coverage.ActivationsWithoutRole++;
                    Coverage.MissingKeys.Add($"{a.DefinitionId}#{a.AbilityIndex} ({a.Sentence})");
                }
            }
        if (_view.ActivePlayer != _seat) return Pass(r);
        int? landPick = LandToPlay(r);
        AvailableAction? best = null;
        int bestScore = 0;
        foreach (var a in r.Available.Where(a => a.Type != PriorityActionType.Pass)
                     .OrderByDescending(a => ActionManaValue(a)).ThenBy(a => a.DefinitionId, StringComparer.Ordinal)
                     .ThenBy(a => a.CardObjectId).ThenBy(a => a.AbilityIndex).ThenBy(a => (int)a.Type))
        {
            int s = Score(a, r, landPick);
            if (s > bestScore) { best = a; bestScore = s; }
        }
        Chosen = best;
        if (best == null) return Pass(r);
        if (best.Type == PriorityActionType.ActivateAbility && IsEquip(best) && BestCreatureFor(best.CardObjectId) is { } host)
            _equipTarget[best.CardObjectId] = host.ObjectId;
        if (best.Payable || best.ManaPlan.IsDefaultOrEmpty)
            return Submit(r, best.Type, best.CardObjectId, best.AbilityIndex);
        foreach (var st in best.ManaPlan) _plan.Enqueue((st.Type, st.ObjectId, st.AbilityIndex, st.Choice));
        _plan.Enqueue((best.Type, best.CardObjectId, best.AbilityIndex, null));
        _window = (_view.TurnNumber, _view.Step);
        return Next(r);
    }

    private int ActionManaValue(AvailableAction a) => a.Type == PriorityActionType.CastAdventure
        ? (Facts(a.DefinitionId)?.AdventureId is string adv ? ManaValue(adv) : 0)
        : ManaValue(a.DefinitionId);

    private bool IsEquip(AvailableAction a) =>
        a.Type == PriorityActionType.ActivateAbility && ActivationRole(a.CardObjectId, a.DefinitionId, a.AbilityIndex) == null && IsEquipmentCard(a.DefinitionId);

    /// <summary>The §4 score of one offered action (integers; 0 = never taken).</summary>
    public int Score(AvailableAction a, PriorityActionRequest r, int? landPick)
    {
        var step = r.Step;
        bool main = step is TurnStep.Main1 or TurnStep.Main2;
        switch (a.Type)
        {
            case PriorityActionType.PlayLand:
                return main && a.CardObjectId == landPick ? 10_000 : 0;
            case PriorityActionType.ActivateManaAbility:
                return 0;
            case PriorityActionType.CastSpell:
            case PriorityActionType.CastAdventure:
            {
                bool adventure = a.Type == PriorityActionType.CastAdventure;
                int mv = ActionManaValue(a);
                // Sneak (702.190a): the only cast the bot makes in its declare blockers step.
                if (step == TurnStep.DeclareBlockers && !adventure && HasSneak(a.DefinitionId))
                    return a.Affordable && SneakWorthIt(a.DefinitionId) ? 1_000 + mv : 0;
                if (!main || !a.Affordable) return 0;
                if (!adventure && _view.Seats[_seat].CommandZone.Any(c => c.ObjectId == a.CardObjectId))
                    return 1_000 + Profile.CommanderFocus + mv;
                // The two halves of one card: when its Adventure sweeps enough (the row below), the creature side
                // waits, to be cast from exile later (test 17; CR 715.4).
                if (!adventure && r.Available.Any(x => x.Type == PriorityActionType.CastAdventure && x.CardObjectId == a.CardObjectId
                        && x.Affordable && Profile.CastRole(x.DefinitionId, true) == "sweeperOpponents") && SweepValue() >= Profile.RemovalPatience)
                    return 0;
                var role = Profile.CastRole(a.DefinitionId, adventure) ?? "spell";
                // Before combat, a sneak creature waits while an attacker could bring it in; in the second main phase
                // it is cast as usual. Plain spells no larger wait with it, so its mana is still there.
                if (step == TurnStep.Main1 && role is "spell" && r.Available.Any(x => x.Type == PriorityActionType.CastSpell
                        && x.Affordable && HasSneak(x.DefinitionId) && mv <= ActionManaValue(x) && SneakMayCome(x.DefinitionId)))
                    return 0;
                switch (role)
                {
                    case "ramp" when OwnTurns <= Profile.RampTurns: return 5_000 + mv;
                    case "ramp": case "spell": case "tapLand": return 1_000 + mv;
                    case "sweeperOpponents":
                    {
                        int kill = SweepValue();
                        return kill >= Profile.RemovalPatience ? 1_000 + kill : 0;
                    }
                    case "removal":
                    {
                        // The ward guard (§5) matters only when the spell targets: PlayerApi 1.5.0 says how many it asks for.
                        var t = a.TargetsRequired == 0 ? Threats().FirstOrDefault() : Threats().FirstOrDefault(x => x.WardCost == null);
                        return t != null && ThreatValue(t) >= Profile.RemovalPatience ? 1_000 + ThreatValue(t) : 0;
                    }
                    default: return 0;   // protect: never in bot v1 (§4); fetchLand/draw/pump/never are not cast roles
                }
            }
            case PriorityActionType.ActivateAbility:
            {
                if (!a.Affordable || a.IsManaAbility) return 0;
                var role = ActivationRole(a.CardObjectId, a.DefinitionId, a.AbilityIndex);
                if (role == null)
                {
                    if (!IsEquipmentCard(a.DefinitionId) || step != TurnStep.Main1) return 0;
                    if (_equippedThisTurn.Contains((_view.TurnNumber, a.CardObjectId))) return 0;
                    var host = BestCreatureFor(a.CardObjectId);
                    return host == null ? 0 : 500 + PermanentValue(host);
                }
                switch (role)
                {
                    case "copyTrigger":
                        return HelpfulOwnTriggers().Any() ? 900 : 0;
                    case "fetchLand":
                        return step == TurnStep.Main1 && _view.Seats[_seat].Life >= Profile.MinLifeToFetch ? 9_000 : 0;
                    case "draw":
                        return step == TurnStep.Main2 ? 100 : 0;
                    case "pumpSelf":
                        return step == TurnStep.DeclareBlockers && Permanent(a.CardObjectId) is { } src && Unblocked(src) ? 50 : 0;
                    case "pumpTeam":
                        return step == TurnStep.DeclareBlockers && _view.Battlefield.Count(x => x.Controller == _seat && Unblocked(x)) >= 2 ? 50 : 0;
                    case "removal":
                    {
                        if (!main) return 0;
                        var t = _view.Battlefield.Where(x => x.Controller != _seat && x.WardCost == null
                                && (IsCreature(x) || Has(x.Types, "Artifact") || Has(x.Types, "Planeswalker")))
                            .Select(ThreatValue).DefaultIfEmpty(0).Max();
                        return t >= Profile.RemovalPatience ? 800 + t : 0;
                    }
                    case "removalTapped":
                    {
                        if (!main) return 0;
                        var t = _view.Battlefield.Where(x => x.Controller != _seat && x.WardCost == null && x.Tapped && IsCreature(x))
                            .Select(ThreatValue).DefaultIfEmpty(0).Max();
                        return t >= Profile.RemovalPatience ? 800 + t : 0;
                    }
                    case "loyalty":
                        return main ? 600 : 0;
                    case "boost":   // ahead of a plain loyalty ability only when there is a creature to help
                        return !main ? 0 : _view.Battlefield.Any(x => x.Controller == _seat && IsCreature(x)) ? 610 : 500;
                    case "level":
                        return step == TurnStep.Main2 ? 300 : 0;   // after the spells: with the mana left over
                    case "hideawayLand":
                        return main && _view.Exile.Any(c => c.ExiledWith == a.CardObjectId)
                            && _view.Battlefield.Where(x => x.Controller == _seat && IsCreature(x)).Aggregate(0, (t, x) => Total(new[] { t, x.Power ?? 0 })) >= 10 ? 700 : 0;
                    case "forge":
                    {
                        // Exile a top card that is neither castable now nor a land the hand is short of.
                        if (!main || _view.Self.LibraryTop is not { } top || _view.Seats[_seat].Life < Profile.MinLifeToFetch) return 0;
                        if (r.Available.Any(x => x.CardObjectId == top.ObjectId)) return 0;
                        return IsLandCard(top.DefinitionId) && !_view.Self.Hand.Any(c => IsLandCard(c.DefinitionId)) ? 0 : 150;
                    }
                    default:
                        return 0;   // never (and mana abilities offered as ActivateAbility: mana only through plans)
                }
            }
            default:
                return 0;
        }
    }

    private bool Unblocked(PermanentView p) =>
        p.AttackingPlayer != null && !_view.Battlefield.Any(b => !b.BlockingAttackers.IsDefaultOrEmpty && b.BlockingAttackers.Contains(p.ObjectId));

    /// <summary>§4 Easy Pickings: the total value of opposing creatures with toughness − damage ≤ 1, not indestructible.</summary>
    private int SweepValue() => _view.Battlefield
        .Where(x => x.Controller != _seat && IsCreature(x) && (x.Toughness ?? 0) - x.Damage <= 1 && !Has(x.Keywords, "indestructible"))
        .Aggregate(0, (t, x) => Total(new[] { t, PermanentValue(x) }));

    /// <summary>§5 removal order: opposing creatures, highest value, the commander first on a tie, then highest power, then
    /// object id; one it can finish (damage ≥ toughness − damage marked) is not judged here (no damage card in the decks).</summary>
    private IEnumerable<PermanentView> Threats() => _view.Battlefield
        .Where(x => x.Controller != _seat && IsCreature(x))
        .OrderByDescending(ThreatValue).ThenByDescending(x => x.CommanderKey != null).ThenByDescending(x => x.Power ?? 0).ThenBy(x => x.ObjectId);

    /// <summary>
    /// §4a: a land with role tapLand when the mana isn't needed this turn (no nonland card in hand with mana value ≤
    /// untapped lands + untapped ramp permanents + 1 is unaffordable now); otherwise a land without that role. Ties:
    /// definition id, then object id. Null when no land is offered.
    /// </summary>
    public int? LandToPlay(PriorityActionRequest r)
    {
        var lands = r.Available.Where(a => a.Type == PriorityActionType.PlayLand)
            .OrderBy(a => a.DefinitionId, StringComparer.Ordinal).ThenBy(a => a.CardObjectId).ToList();
        if (lands.Count == 0) return null;
        int sources = _view.Battlefield.Count(x => x.Controller == _seat && !x.Tapped
            && (IsLand(x) || Profile.CastRole(x.DefinitionId, false) == "ramp"));
        bool needMana = _view.Self.Hand.Any(c =>
            !IsLandCard(c.DefinitionId) && ManaValue(c.DefinitionId) <= sources + 1
            && !r.Available.Any(a => a.CardObjectId == c.ObjectId && a.Type is PriorityActionType.CastSpell or PriorityActionType.CastAdventure && a.Affordable));
        bool Tapped(AvailableAction a) => Profile.CastRole(a.DefinitionId, false) == "tapLand";
        var pick = needMana
            ? lands.FirstOrDefault(a => !Tapped(a)) ?? lands[0]
            : lands.FirstOrDefault(Tapped) ?? lands[0];
        return pick.CardObjectId;
    }

    /// <summary>
    /// §4b: the own commander on the battlefield; else the best evasive creature (keyword in evasionKeywords, highest
    /// value); else the highest derived power; ties by object id. <c>wide</c>: the best creature carrying no equipment,
    /// and an Equipment already attached stays where it is. Null when that creature already carries this Equipment.
    /// </summary>
    public PermanentView? BestCreatureFor(int equipmentId)
    {
        var eq = Permanent(equipmentId);
        if (eq == null) return null;
        var mine = _view.Battlefield.Where(x => x.Controller == _seat && IsCreature(x));
        if (Profile.BoardStyle == "wide")
        {
            if (eq.AttachedToObjectId != null) return null;
            mine = mine.Where(x => x.AttachedHere.IsDefaultOrEmpty || !x.AttachedHere.Any(id => Permanent(id) is { } a && IsEquipmentCard(a.DefinitionId)));
        }
        var best = BestCreature(mine.ToList());
        return best == null || eq.AttachedToObjectId == best.ObjectId ? null : best;
    }

    public PermanentView? BestCreature(IReadOnlyList<PermanentView> creatures)
    {
        var cmd = creatures.Where(IsOwnCommander).OrderBy(x => x.ObjectId).FirstOrDefault();
        if (cmd != null) return cmd;
        var evasive = creatures.Where(x => Profile.EvasionKeywords.Any(k => Has(x.Keywords, k)))
            .OrderByDescending(PermanentValue).ThenBy(x => x.ObjectId).FirstOrDefault();
        if (evasive != null) return evasive;
        return creatures.OrderByDescending(x => x.Power ?? 0).ThenBy(x => x.ObjectId).FirstOrDefault();
    }

    // ---------------------------------------------------------------- following a mana plan (as random-2 1.2.0)

    private DecisionResponse? Intercept(DecisionRequest request)
    {
        if (!FollowingPlan) return null;
        if (request is ManaChoiceRequest mc && _choicePending)
        {
            _choicePending = false;
            var c = _pendingChoice;
            _pendingChoice = null;
            if (mc.Options.IsDefaultOrEmpty || c is not ManaColor col) return null;   // combinations: first one (table)
            int idx = mc.Options.IndexOf(col);
            if (idx < 0) throw new AgentFailure($"bot-v1: plan colour {col} is not an option of the mana choice for {mc.SourceObjectId}/{mc.AbilityIndex}");
            return new ManaChoiceResponse(mc.RequestId, mc.PlayerIndex, idx);
        }
        _choicePending = false;
        _pendingChoice = null;
        if (request is PriorityActionRequest pr && _plan.Count > 0 && (_view.TurnNumber, _view.Step) == _window)
        {
            var s = _plan.Peek();
            if (pr.Available.Any(a => a.Type == s.Type && a.CardObjectId == s.ObjectId && a.AbilityIndex == s.AbilityIndex))
                return Next(pr);
        }
        _plan.Clear();
        return null;
    }

    private PriorityActionResponse Next(PriorityActionRequest r)
    {
        var s = _plan.Dequeue();
        if (s.Type is PriorityActionType.ActivateManaAbility or PriorityActionType.ActivateAbility && _plan.Count > 0)
        {
            _choicePending = true;
            _pendingChoice = s.Choice;
        }
        return Submit(r, s.Type, s.ObjectId, s.AbilityIndex);
    }

    private static PriorityActionResponse Submit(PriorityActionRequest r, PriorityActionType type, int objectId, int abilityIndex) =>
        new(r.RequestId, r.PlayerIndex, type, objectId, abilityIndex);

    private static PriorityActionResponse Pass(PriorityActionRequest r) => Submit(r, PriorityActionType.Pass, 0, 0);

    // ---------------------------------------------------------------- targets (§2, §5)

    private static List<TargetOption> NoWard(ImmutableArray<TargetOption> options)
    {
        var free = options.Where(o => o.WardCost == null).ToList();
        return free.Count > 0 ? free : options.ToList();
    }

    private Target CastTarget(TargetSelectionRequest r)
    {
        var role = Profile.CastRole(r.DefinitionId, r.DefinitionId.EndsWith("::adventure", StringComparison.Ordinal));
        // A prepared creature's copy that takes a card (Restore Relic): the highest mana value one, then object id.
        if (r.DefinitionId.EndsWith("::prepare", StringComparison.Ordinal) && r.Options.All(o => o.Type == TargetType.Card))
        {
            var cards = _view.Seats[_seat].Graveyard;
            var best = r.Options
                .OrderByDescending(o => cards.FirstOrDefault(c => c.ObjectId == o.Id) is { } c ? ManaValue(c.DefinitionId) : 0)
                .ThenBy(o => o.Id).First();
            return new Target(best.Type, best.Id);
        }
        // An Aura with no role goes on the own best creature, as a boost does.
        if (role is null or "spell" && (Facts(r.DefinitionId)?.Subtypes.Contains("Aura") ?? false)) role = "boost";
        return ByRole(r.Options, role, r.DefinitionId);
    }

    private Target AbilityTarget(AbilityTargetsRequest r)
    {
        var src = Permanent(r.SourceObjectId);
        var pool = NoWard(r.Options);
        // Strionic Resonator: the topmost own trigger worth a copy.
        if (pool.All(o => o.Type == TargetType.StackItem))
        {
            var trigger = HelpfulOwnTriggers().Select(s => s.StackId).FirstOrDefault(sid => pool.Any(o => o.Id == sid), pool[0].Id);
            return new Target(TargetType.StackItem, trigger);
        }
        // Frodo's trigger (§2): the options are Equipment; the one not yet on the trigger's source with the highest mana
        // value, then object id.
        if (r.TriggerId != null && pool.All(o => o.Type == TargetType.Permanent && Permanent(o.Id) is { } e && IsEquipmentCard(e.DefinitionId)))
        {
            var pick = pool.Select(o => Permanent(o.Id)!).Where(e => e.AttachedToObjectId != r.SourceObjectId)
                .OrderByDescending(e => ManaValue(e.DefinitionId)).ThenBy(e => e.ObjectId).FirstOrDefault()
                ?? Permanent(pool[0].Id)!;
            return new Target(TargetType.Permanent, pick.ObjectId);
        }
        // Equip (§4b): the creature chosen when it was activated, else the best of the options.
        if (r.TriggerId == null && src != null && ActivationRole(src.ObjectId, src.DefinitionId, r.AbilityIndex) == null && IsEquipmentCard(src.DefinitionId))
        {
            _equippedThisTurn.Add((_view.TurnNumber, src.ObjectId));
            if (_equipTarget.TryGetValue(r.SourceObjectId, out var chosen) && pool.Any(o => o.Type == TargetType.Permanent && o.Id == chosen))
                return new Target(TargetType.Permanent, chosen);
            var hosts = pool.Where(o => o.Type == TargetType.Permanent).Select(o => Permanent(o.Id)).OfType<PermanentView>().ToList();
            if (BestCreature(hosts) is { } h) return new Target(TargetType.Permanent, h.ObjectId);
            return new Target(pool[0].Type, pool[0].Id);
        }
        string? def = src?.DefinitionId ?? (_seenDefs.TryGetValue(r.SourceObjectId, out var seen) ? seen : null);
        var role = def == null ? null : r.TriggerId == null ? ActivationRole(r.SourceObjectId, def, r.AbilityIndex) : Profile.TriggerRole(def);
        // An Equipment's own trigger attaches it: the own best creature.
        if (role == null && r.TriggerId != null && def != null && IsEquipmentCard(def)) role = "boost";
        return ByRole(r.Options, role, def == null ? $"object {r.SourceObjectId}" : r.TriggerId == null ? $"{def}#{r.AbilityIndex}" : $"{def}#trigger");
    }

    /// <summary>
    /// §2 by role: removal → the opponent's biggest threat (§5); protect → the own best creature (§4b order); anything
    /// else → the first option that is a permanent the seat controls, else the first option. Never an option with a ward
    /// cost while another has none. A target request for a card without a role key is counted (coverage).
    /// </summary>
    private Target ByRole(ImmutableArray<TargetOption> options, string? role, string key)
    {
        var pool = NoWard(options);
        var perms = pool.Where(o => o.Type == TargetType.Permanent).Select(o => Permanent(o.Id)).OfType<PermanentView>().ToList();
        switch (role)
        {
            case "removal" or "removalTapped":
            {
                var t = Threats().FirstOrDefault(x => perms.Any(p => p.ObjectId == x.ObjectId));
                if (t != null) return new Target(TargetType.Permanent, t.ObjectId);
                // No opposing creature to hit: an opponent (the one §5 step 1 would attack: most power, then life, then
                // turn order), then an opposing permanent; never the seat itself or its own permanents.
                var foe = pool.Where(o => o.Type == TargetType.Player && o.Id != _seat)
                    .OrderByDescending(o => _view.Battlefield.Where(x => x.Controller == o.Id).Sum(x => (long)(x.Power ?? 0)))
                    .ThenByDescending(o => _view.Seats[o.Id].Life).ThenBy(o => (o.Id - _seat + _view.Seats.Length) % _view.Seats.Length)
                    .FirstOrDefault();
                if (foe != null) return new Target(TargetType.Player, foe.Id);
                var theirs = perms.Where(x => x.Controller != _seat).OrderByDescending(PermanentValue).ThenBy(x => x.ObjectId).FirstOrDefault();
                if (theirs != null) return new Target(TargetType.Permanent, theirs.ObjectId);
                break;
            }
            case "protect" or "boost":
            {
                var b = BestCreature(perms.Where(x => x.Controller == _seat && IsCreature(x)).ToList());
                if (b != null) return new Target(TargetType.Permanent, b.ObjectId);
                break;
            }
            case null or "spell":
                Coverage.SpellTargetRequests++;
                Coverage.SpellTargetKeys.Add(key);
                break;
        }
        var own = pool.FirstOrDefault(o => o.Type == TargetType.Permanent && Permanent(o.Id) is { } x && x.Controller == _seat);
        var o2 = own ?? pool[0];
        return new Target(o2.Type, o2.Id);
    }

    /// <summary>
    /// A refused target (engine 0.3.40 refuses a target whose total the seat can't pay): the other options in request
    /// order, those without a ward cost first; once every option is refused, a cancelable request gets a CancelResponse
    /// (PlayerApi 1.4.0), any other none (P5). A refused attack where the request has an attack group gets the engine's
    /// Suggested (R-13, 0.3.88). No other follow-up: a refused block or any other answer is a P5 bug.
    /// </summary>
    public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse rejected, int attempt)
    {
        if (r is DeclareAttackersRequest { MustAttackTogether: not null, Suggested: { } legal } da && rejected is DeclareAttackersResponse && attempt == 1)
            return new DeclareAttackersResponse(da.RequestId, da.PlayerIndex, legal);
        if (r is ChooseCopyTargetsRequest c && rejected is ChooseCopyTargetsResponse { Targets.IsDefaultOrEmpty: false } && attempt == 1)
            return new ChooseCopyTargetsResponse(c.RequestId, c.PlayerIndex, ImmutableArray<Target>.Empty);
        var options = r switch { TargetSelectionRequest t => t.Options, AbilityTargetsRequest a => a.Options, _ => default };
        if (options.IsDefaultOrEmpty) return null;
        Target? refused = rejected switch
        {
            TargetSelectionResponse t when !t.Targets.IsDefaultOrEmpty => t.Targets[0],
            AbilityTargetsResponse a when !a.Targets.IsDefaultOrEmpty => a.Targets[0],
            _ => null,
        };
        if (refused == null) return null;
        if (attempt == 1 || _retryRequest != r.RequestId)
        {
            _retryRequest = r.RequestId;
            _retryOrder.Clear();
            var others = Enumerable.Range(0, options.Length).Where(i => options[i].Type != refused.Type || options[i].Id != refused.Id).ToList();
            foreach (var i in others.Where(i => options[i].WardCost == null)) _retryOrder.Enqueue(i);
            foreach (var i in others.Where(i => options[i].WardCost != null)) _retryOrder.Enqueue(i);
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

    // ---------------------------------------------------------------- sneak and copies (§18)

    private bool HasSneak(string definitionId) => HasSneak(Facts(definitionId));

    /// <summary>Whether the card has sneak (702.190a), read from its text: the facts list no keyword for it.</summary>
    public static bool HasSneak(CardFactsView? f) =>
        f != null && (f.Text ?? "").Split('\n').Any(l => l.StartsWith("Sneak ", StringComparison.Ordinal));

    /// <summary>The definition of a card the seat is casting: from its hand, its graveyard or its command zone.</summary>
    private string CardDef(int objectId) => _view.Self.Hand.Concat(_view.Seats[_seat].Graveyard).Concat(_view.Seats[_seat].CommandZone)
        .FirstOrDefault(c => c.ObjectId == objectId)?.DefinitionId ?? "";

    /// <summary>The combat damage a creature of this power and these keywords deals: double strike deals it twice.</summary>
    private static int Hit(int? power, ImmutableArray<string> keywords) => Total(Enumerable.Repeat(power ?? 0, Has(keywords, "double_strike") ? 2 : 1));

    /// <summary>A creature may leave combat for the sneak creature when it hits less hard, or as hard and has an ability
    /// on entering (cast again). Never the own commander.</summary>
    private bool WorthReturning(PermanentView p, string sneakCard)
    {
        if (Facts(sneakCard) is not { } f || IsOwnCommander(p)) return false;
        int mine = Hit(p.Power, p.Keywords), theirs = Hit(f.Power, f.Keywords);
        return mine < theirs || (mine == theirs && !p.IsToken && (Facts(p.DefinitionId)?.Text ?? "").Contains(" enters", StringComparison.Ordinal));
    }

    private bool SneakWorthIt(string sneakCard) => _view.Step == TurnStep.DeclareBlockers
        && _view.Battlefield.Any(p => p.Controller == _seat && Unblocked(p) && WorthReturning(p, sneakCard));

    /// <summary>Before combat: an own creature that could attack this turn would be worth returning.</summary>
    private bool SneakMayCome(string sneakCard) => _view.Battlefield.Any(p => p.Controller == _seat && IsCreature(p) && !p.Tapped
        && (!p.SummoningSick || Has(p.Keywords, "haste")) && !Has(p.Keywords, "defender") && (p.Power ?? 0) > 0 && WorthReturning(p, sneakCard));

    /// <summary>The attacker to return: the sneak creature attacks what it attacked, so the monarch first (the crown
    /// changes hands on a hit), then the least damage, then object id.</summary>
    private int ReturnForSneak(ImmutableArray<ImmutableArray<int>> options)
    {
        (int, int, int) Rank(int i) => !options[i].IsDefaultOrEmpty && Permanent(options[i][0]) is { } p
            ? (p.AttackingPlayer is int d && d == _view.Monarch ? 0 : 1, Hit(p.Power, p.Keywords) + (IsOwnCommander(p) ? 1_000 : 0), p.ObjectId)
            : (2, 0, i);
        return Enumerable.Range(0, options.Length).OrderBy(Rank).First();
    }

    /// <summary>Own triggered abilities on the stack that a copy helps: all but those that cost the bot something.</summary>
    private IEnumerable<StackItemView> HelpfulOwnTriggers() => _view.Stack.Reverse()
        .Where(s => s.Kind == StackItemKind.TriggeredAbility && s.Controller == _seat && !Harms(s.Description));

    private static bool Harms(string? description) => description != null
        && new[] { "sacrifice", "lose", "discard", "damage to you" }.Any(w => CardSentence(description).Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>A triggered ability's line without what set it off (PlayerApi 1.37.0: "Ox died. Whenever ...").</summary>
    private static string CardSentence(string line)
    {
        var m = Regex.Match(line, "\\b(When|Whenever|At the)\\b", RegexOptions.CultureInvariant);
        return m.Success ? line[m.Index..] : line;
    }

    /// <summary>New targets for a copy, or for a spell or ability (PlayerApi 1.33.0): keep them all, except that a removal
    /// aimed at the bot or its own permanent is moved to the first opposing option.</summary>
    private ImmutableArray<Target> CopyTargets(ChooseCopyTargetsRequest r)
    {
        if (r.Current is not { } now) return ImmutableArray<Target>.Empty;
        var def = r.CopiedDefinitionId;
        if ((Profile.CastRole(def, false) ?? Profile.TriggerRole(def)) is not ("removal" or "removalTapped"))
            return ImmutableArray<Target>.Empty;
        bool Mine(Target t) => t.Type == TargetType.Player ? t.Id == _seat : t.Type == TargetType.Permanent && Permanent(t.Id)?.Controller == _seat;
        var next = now.ToArray();
        bool moved = false;
        for (int i = 0; i < next.Length; i++)
        {
            if (!Mine(next[i])) continue;
            var other = r.Options.Select(o => new Target(o.Type, o.Id)).Where(t => !Mine(t) && !next.Contains(t)).Cast<Target?>().FirstOrDefault();
            if (other != null) { next[i] = other; moved = true; }
        }
        return moved ? next.ToImmutableArray() : ImmutableArray<Target>.Empty;
    }

    // ---------------------------------------------------------------- costs, search, arrange, "you may" (§2, §5)

    private int CheapestSet(ImmutableArray<ImmutableArray<int>> options)
    {
        int best = 0, bestCost = int.MaxValue;
        for (int i = 0; i < options.Length; i++)
        {
            int c = options[i].IsDefault ? 0 : options[i].Sum(HandValue);
            if (c < bestCost) { best = i; bestCost = c; }
        }
        return best;
    }

    private static string Def(ImmutableArray<string> defs, int i) => !defs.IsDefault && i < defs.Length ? defs[i] ?? "" : "";

    /// <summary>The colour each basic land type makes (CR 305.6).</summary>
    private static readonly (string Type, string Color)[] BasicTypes =
        { ("Plains", "W"), ("Island", "U"), ("Swamp", "B"), ("Mountain", "R"), ("Forest", "G") };

    /// <summary>§5 search order, for lands: need(colour) = that colour's pips in the hand's spells minus the own untapped
    /// lands whose basic land types make it; a land's need is the highest over its basic land types.</summary>
    private int LandNeed(string definitionId)
    {
        var f = Facts(definitionId);
        if (f == null) return int.MinValue;
        int best = int.MinValue;
        foreach (var (type, color) in BasicTypes)
        {
            if (!Has(f.Subtypes, type)) continue;
            int pips = _view.Self.Hand.Where(c => !IsLandCard(c.DefinitionId))
                .Sum(c => Facts(c.DefinitionId)?.ManaCost is ManaCost mc ? Pips(mc, color) : 0);
            int sources = _view.Battlefield.Count(x => x.Controller == _seat && !x.Tapped && IsLand(x) && Has(x.Subtypes, type));
            best = Math.Max(best, pips - sources);
        }
        return best;
    }

    private static int Pips(ManaCost c, string color) => color switch
    {
        "W" => c.White, "U" => c.Blue, "B" => c.Black, "R" => c.Red, _ => c.Green,
    };

    /// <summary>Indices of cards in §5 search order: all lands → by need, then definition id, object id; otherwise the
    /// highest mana value first, then definition id, object id.</summary>
    private List<int> SearchOrder(ImmutableArray<int> cards, Func<int, string> def)
    {
        bool allLands = cards.All(c => IsLandCard(def(c)));
        return allLands
            ? cards.OrderByDescending(c => LandNeed(def(c))).ThenBy(c => def(c), StringComparer.Ordinal).ThenBy(c => c).ToList()
            : cards.OrderByDescending(c => ManaValue(def(c))).ThenBy(c => def(c), StringComparer.Ordinal).ThenBy(c => c).ToList();
    }

    /// <summary>Take Max (capped at the eligible count, at least Min): the most a search allows, in §5 search order.</summary>
    private List<int> SearchPicks(SearchLibraryRequest r)
    {
        int max = Math.Min(r.Max, r.Eligible.Length);
        int count = Math.Max(Math.Min(Math.Max(r.Min, 0), max), max);
        string D(int id) { int i = r.Cards.IndexOf(id); return i < 0 ? "" : Def(r.CardDefinitions, i); }
        return SearchOrder(r.Eligible, D).Take(count).ToList();
    }

    /// <summary>Cheapest first (mana value low first, then definition id, object id); the first listed is put on top.</summary>
    private List<int> ArrangeCheapestFirst(ImmutableArray<int> cards, ImmutableArray<string> defs)
    {
        string D(int id) => Def(defs, cards.IndexOf(id));
        return cards.OrderBy(c => ManaValue(D(c))).ThenBy(c => D(c), StringComparer.Ordinal).ThenBy(c => c).ToList();
    }

    /// <summary>Cultivate (§2): the land making the colour the hand needs most goes to the first slot; the rest follow in
    /// search order.</summary>
    private List<int> AssignByNeed(ImmutableArray<int> cards, ImmutableArray<string> defs)
    {
        string D(int id) => Def(defs, cards.IndexOf(id));
        return SearchOrder(cards, D);
    }

    /// <summary>A colour: the one most of the opponents' permanents have. A creature type: the one most of the seat's
    /// creatures and creature cards in hand have. Ties and none: the first in the engine's list.</summary>
    private string ChooseWord(ChooseWordRequest r)
    {
        var seen = r.WordKind == "color"
            ? _view.Battlefield.Where(b => b.Controller != _seat).SelectMany(b => b.Colors.IsDefault ? Enumerable.Empty<string>() : b.Colors)
            : _view.Battlefield.Where(b => b.Controller == _seat && IsCreature(b)).SelectMany(b => b.Subtypes.IsDefault ? Enumerable.Empty<string>() : b.Subtypes)
                .Concat(_view.Self.Hand.Select(c => Facts(c.DefinitionId)).Where(f => f != null && Has(f.Types, "Creature"))
                    .SelectMany(f => f!.Subtypes.IsDefault ? Enumerable.Empty<string>() : f.Subtypes));
        var count = seen.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return r.Options.Select((o, i) => (o, i)).OrderByDescending(x => count.GetValueOrDefault(x.o)).ThenBy(x => x.i).First().o;
    }

    /// <summary>The offered creature type most of the bot's own cards have, counted over every one of them it may see
    /// (battlefield, hand, command zone, graveyard); the first option on a tie or when none has any.</summary>
    private string OwnType(ImmutableArray<string> options)
    {
        var mine = _view.Battlefield.Where(b => b.Controller == _seat && !b.IsToken).Select(b => b.DefinitionId)
            .Concat(_view.Self.Hand.Select(c => c.DefinitionId))
            .Concat(_view.Seats[_seat].CommandZone.Select(c => c.DefinitionId))
            .Concat(_view.Seats[_seat].Graveyard.Select(c => c.DefinitionId));
        var count = mine.Select(Facts).Where(f => f != null && Has(f.Types, "Creature") && !f.Subtypes.IsDefault)
            .SelectMany(f => f!.Subtypes).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return options.Select((o, i) => (o, i)).OrderByDescending(x => count.GetValueOrDefault(x.o)).ThenBy(x => x.i).First().o;
    }

    private bool OptionalAnswer(OptionalEffectRequest r)
    {
        // 118.12a: "unless you pay" is asked only when the seat can pay; paying keeps its spell or ability.
        if (r.Cost != null) return true;
        var source = _view.Stack.FirstOrDefault(s => s.StackId == r.SourceStackId)?.DefinitionId;
        foreach (var row in Profile.Optional)
            if (row.Matches(source)) return row.Answer;
        return Profile.OptionalDefault;
    }
}
