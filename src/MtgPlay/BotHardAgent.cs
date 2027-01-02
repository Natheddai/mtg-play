using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using MtgEngine;

namespace MtgPlay;

/// <summary>An agent that is told its own deck list when its game starts (P2 allows it), never another's.</summary>
public interface IDeckAware
{
    void SetDeck(Deck deck);
}

/// <summary>
/// bot-hard (ruling PLAY-2027-01-01-hard-bot, docs/BOT_HARD.md): bot v1, plus looking ahead. For a priority action, the
/// attackers and the blocks it tries the choices on imagined copies of the game, plays each on with bot v1 in every
/// seat until its own next turn, and keeps bot v1's choice unless another scores clearly better. Every other question is
/// answered as bot v1 does. A fixed number of tries per decision, never a clock; whole numbers only.
/// </summary>
public sealed class BotHardAgent : IAgent, IDeckAware, ICoverageReporter
{
    public const string AgentName = "bot-hard";
    public const string AgentVersion = "1.0.0";
    /// <summary>Lines played ahead for one decision.</summary>
    public const int Tries = 24;
    /// <summary>Lines played ahead while the board is small.</summary>
    public const int OpenTries = 60;
    /// <summary>Past this many permanents a try costs more, so there are fewer of them: a count, never a clock.</summary>
    private const int BigBoard = 30;
    /// <summary>Past this many permanents nothing is searched: a try is too slow, and bot v1's answer stands.</summary>
    private const int HugeBoard = 75;
    /// <summary>What a decision may cost, by how crowded the board is: choices looked at, worlds each is first tried
    /// on, and the most worlds a finalist gets. A try costs more the more there is on the board.</summary>
    private static (int Candidates, int First, int MaxWorlds) Room(PlayerView v) => v.Battlefield.Length switch
    {
        <= 30 => (12, 3, 10),
        <= 45 => (5, 1, 4),
        <= 60 => (3, 1, 3),
        _ => (3, 1, 2),
    };
    /// <summary>Other targets tried: for one action, and in all.</summary>
    private const int AimsPerAction = 3;
    private const int ExtraAims = 4;
    /// <summary>The answers one try may take before it is scored where it stands.</summary>
    private const int MaxAnswers = 500;
    /// <summary>The choices that get more than their first worlds, bot v1's among them.</summary>
    private const int Finalists = 3;
    /// <summary>How much better, on average, a choice must score to replace bot v1's.</summary>
    private const int Margin = 40;

    public string Name => AgentName;
    public string Version => AgentVersion;
    public string? Profile => _core.Profile.Id;
    public RoleCoverage Coverage => _core.Coverage;

    /// <summary>Wall-clock milliseconds of each searched decision, for the run's report only: nothing reads it to play.</summary>
    public static readonly ConcurrentBag<int> Timings = new();

    private readonly BotProfile _profile;
    private readonly BotV1Core _core;
    private Deck? _deck;
    /// <summary>The target the search picked for the action it is casting, until it is asked for.</summary>
    private Target? _aim;

    public BotHardAgent(BotProfile profile)
    {
        _profile = profile;
        _core = new BotV1Core(profile);
    }

    public void SetDeck(Deck deck) => _deck = deck;

    public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx) =>
        _core.FollowUp(request, rejected, attempt);

    public DecisionResponse Decide(DecisionRequest request, AgentContext ctx)
    {
        var view = ctx.Me.View();
        var facts = SeatFacts.For(ctx.Me);
        bool planned = _core.FollowingPlan;
        var usual = _core.Decide(request, ctx.Seat, view, facts, new SeatCombatPreview(ctx.Me));
        if (_aim is { } aim && Aimed(request, aim) is { } aimed) { _aim = null; return aimed; }
        if (!planned && request is PriorityActionRequest) _aim = null;
        if (planned || _deck == null) return usual;
        return request switch
        {
            PriorityActionRequest r => Act(r, (PriorityActionResponse)usual, view, facts, ctx),
            DeclareAttackersRequest r => Attack(r, (DeclareAttackersResponse)usual, view, facts, ctx),
            DeclareBlockersRequest r => Block(r, (DeclareBlockersResponse)usual, view, facts, ctx),
            _ => usual,
        };
    }

    // ---------------------------------------------------------------- the choices

    /// <summary>One choice to try: how it is first answered in an imagined game.</summary>
    private delegate DecisionResponse? First(DecisionRequest pending, BotV1Core core);

    private DecisionResponse Act(PriorityActionRequest r, PriorityActionResponse usual, PlayerView view,
        Func<string, CardFactsView?> facts, AgentContext ctx)
    {
        // A land drop that bot v1 takes is taken: there is nothing to look ahead for.
        var chosen = _core.Chosen ?? r.Available.FirstOrDefault(a => a.Type == PriorityActionType.Pass);
        if (usual.Action == PriorityActionType.PlayLand || chosen == null || r.MustAct) return usual;
        var actions = new List<AvailableAction> { chosen };
        var seen = new HashSet<(PriorityActionType, string, int)> { (chosen.Type, chosen.DefinitionId, chosen.AbilityIndex) };
        foreach (var a in r.Available.OrderBy(a => a.Type == PriorityActionType.Pass ? 0 : 1)
                     .ThenBy(a => a.DefinitionId, StringComparer.Ordinal).ThenBy(a => a.CardObjectId).ThenBy(a => a.AbilityIndex).ThenBy(a => (int)a.Type))
        {
            if (a.Type is PriorityActionType.PlayLand or PriorityActionType.ActivateManaAbility || a.IsManaAbility) continue;
            if (a.Type != PriorityActionType.Pass && !a.Affordable && !a.Payable) continue;
            if (seen.Add((a.Type, a.DefinitionId, a.AbilityIndex))) actions.Add(a);
        }
        if (actions.Count > Room(view).Candidates) actions.RemoveRange(Room(view).Candidates, actions.Count - Room(view).Candidates);
        var firsts = actions.Select(Taking).ToList();
        var aims = actions.Select(_ => (Target?)null).ToList();
        // Other targets for what is cast: each is a choice of its own.
        int own = actions.Count;
        for (int i = 0; i < own && firsts.Count < own + ExtraAims; i++)
        {
            if (actions[i].Type == PriorityActionType.Pass) continue;
            foreach (var t in OtherTargets(Taking(actions[i]), view, facts, ctx).Take(Math.Min(AimsPerAction, own + ExtraAims - firsts.Count)))
            {
                actions.Add(actions[i]);
                aims.Add(t);
                firsts.Add(Taking(actions[i]));
            }
        }
        if (actions.Count < 2) return usual;
        int pick = Search(firsts, view, facts, ctx, aims: aims);
        if (pick == 0) return usual;
        _aim = aims[pick];
        return _core.Commit(actions[pick], r);
    }

    private static First Taking(AvailableAction a) => (pending, core) =>
    {
        var p = (PriorityActionRequest)pending;
        // A card in a hidden zone (the top of the library) has another id when imagined: that choice isn't tried.
        var same = p.Available.FirstOrDefault(x => x.Type == a.Type && x.CardObjectId == a.CardObjectId && x.AbilityIndex == a.AbilityIndex);
        return same == null ? null : core.Commit(same, p);
    };

    private static ImmutableArray<TargetOption> SingleOptions(DecisionRequest r) => r switch
    {
        TargetSelectionRequest { Max: 1 } t => t.Options,
        AbilityTargetsRequest { Max: 1 } a => a.Options,
        _ => default,
    };

    private static DecisionResponse? Aimed(DecisionRequest r, Target aim)
    {
        var options = SingleOptions(r);
        if (options.IsDefaultOrEmpty || !options.Any(o => o.Type == aim.Type && o.Id == aim.Id)) return null;
        var targets = ImmutableArray.Create(aim);
        return r is TargetSelectionRequest ? new TargetSelectionResponse(r.RequestId, r.PlayerIndex, targets)
            : new AbilityTargetsResponse(r.RequestId, r.PlayerIndex, targets);
    }

    /// <summary>Takes the choice in one imagined game up to its first single target, and lists the targets worth trying
    /// besides bot v1's: opposing permanents, biggest first, and opponents.</summary>
    private List<Target> OtherTargets(First first, PlayerView view, Func<string, CardFactsView?> facts, AgentContext ctx)
    {
        var none = new List<Target>();
        var imagined = ctx.Me.Imagine(BotHardGuess.Make(view, facts, _deck!, SplitMix64.Mix((ulong)view.TurnNumber))).Game;
        if (imagined == null) return none;
        int me = view.Seat;
        var core = new BotV1Core(_profile);
        Func<string, CardFactsView?> factOf = imagined.CardFacts;
        try
        {
            var root = imagined.Pending!;
            core.Decide(root, me, imagined.View(me), factOf, new BoardCombat(imagined.View(me)));
            core.Abandon();
            var answer = first(root, core);
            if (answer == null || !imagined.Submit(answer).Ok) return none;
            for (int i = 0; i < 12 && imagined.Pending is { } req && req.PlayerIndex == me; i++)
            {
                var v = imagined.View(me);
                var resp = core.Decide(req, me, v, factOf, new BoardCombat(v));
                var options = SingleOptions(req);
                if (!options.IsDefaultOrEmpty)
                {
                    var usual = resp switch
                    {
                        TargetSelectionResponse { Targets.IsDefaultOrEmpty: false } t => t.Targets[0],
                        AbilityTargetsResponse { Targets.IsDefaultOrEmpty: false } a => a.Targets[0],
                        _ => null,
                    };
                    var on = v.Battlefield.ToDictionary(x => x.ObjectId);
                    return options
                        .Where(o => usual == null || o.Type != usual.Type || o.Id != usual.Id)
                        .Where(o => o.Type == TargetType.Player ? o.Id != me
                            : o.Type == TargetType.Permanent && on.TryGetValue(o.Id, out var p) && p.Controller != me)
                        .OrderByDescending(o => o.Type == TargetType.Permanent ? (on[o.Id].Power ?? 0) + (on[o.Id].Toughness ?? 0)
                            + (on[o.Id].CommanderKey != null ? 20 : 0) : 0)
                        .ThenBy(o => o.Id)
                        .Select(o => new Target(o.Type, o.Id)).ToList();
                }
                if (req is PriorityActionRequest && !core.FollowingPlan) return none;
                if (!imagined.Submit(resp).Ok) return none;
            }
        }
        catch (AgentFailure) { }
        return none;
    }

    private DecisionResponse Attack(DeclareAttackersRequest r, DeclareAttackersResponse usual, PlayerView view,
        Func<string, CardFactsView?> facts, AgentContext ctx)
    {
        var can = r.LegalAttackers.Where(a => !a.CanAttackPlayerIndices.IsDefaultOrEmpty).OrderBy(a => a.CreatureId).ToList();
        if (can.Count == 0) return usual;
        var list = new List<ImmutableArray<AttackAssignment>>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Add(IEnumerable<AttackAssignment> attacks)
        {
            var a = attacks.OrderBy(x => x.AttackerId).ToImmutableArray();
            if (keys.Add(string.Join(",", a.Select(x => $"{x.AttackerId}>{x.DefenderPlayerIndex}:{x.PlaneswalkerId}")))) list.Add(a);
        }
        var mine = usual.Assignments;
        Add(mine);
        Add(r.Suggested ?? ImmutableArray<AttackAssignment>.Empty);
        var opponents = can.SelectMany(a => a.CanAttackPlayerIndices).Distinct()
            .OrderBy(s => view.Seats[s].Life).ThenBy(s => s).ToList();
        foreach (var d in opponents)
            Add(can.Where(a => a.CanAttackPlayerIndices.Contains(d)).Select(a => new AttackAssignment(a.CreatureId, d)));
        foreach (var gone in mine.OrderBy(x => x.AttackerId).Take(5)) Add(mine.Where(x => x.AttackerId != gone.AttackerId));
        // One more attacker, or a single one alone: the strongest first.
        foreach (var a in can.Where(a => mine.All(x => x.AttackerId != a.CreatureId))
                     .OrderByDescending(a => view.Battlefield.FirstOrDefault(p => p.ObjectId == a.CreatureId)?.Power ?? 0).Take(4))
            foreach (var d in opponents.Where(a.CanAttackPlayerIndices.Contains).Take(2))
                Add(mine.Append(new AttackAssignment(a.CreatureId, d)));
        if (list.Count > Room(view).Candidates) list.RemoveRange(Room(view).Candidates, list.Count - Room(view).Candidates);
        if (list.Count < 2) return usual;
        var firsts = list.Select(a => (First)((pending, _) => new DeclareAttackersResponse(pending.RequestId, pending.PlayerIndex, a))).ToList();
        int pick = Search(firsts, view, facts, ctx, fewer: list.Select(a => a.Length).ToList());
        return pick == 0 ? usual : new DeclareAttackersResponse(r.RequestId, r.PlayerIndex, list[pick]);
    }

    private DecisionResponse Block(DeclareBlockersRequest r, DeclareBlockersResponse usual, PlayerView view,
        Func<string, CardFactsView?> facts, AgentContext ctx)
    {
        if (r.Attackers.IsDefaultOrEmpty || r.LegalBlockers.IsDefaultOrEmpty || r.MustObey > 0) return usual;
        var list = new List<ImmutableArray<BlockAssignment>>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Add(IEnumerable<BlockAssignment> blocks)
        {
            var b = blocks.OrderBy(x => x.BlockerId).ToImmutableArray();
            if (keys.Add(string.Join(",", b.Select(x => $"{x.BlockerId}>{x.AttackerId}")))) list.Add(b);
        }
        var mine = usual.Assignments;
        Add(mine);
        Add(ImmutableArray<BlockAssignment>.Empty);
        foreach (var gone in mine.OrderBy(x => x.BlockerId).Take(5)) Add(mine.Where(x => x.BlockerId != gone.BlockerId));
        var attackers = r.Attackers.Select(a => a.AttackerId)
            .OrderByDescending(a => view.Battlefield.FirstOrDefault(p => p.ObjectId == a)?.Power ?? 0).ThenBy(a => a).ToList();
        foreach (var at in attackers)
            foreach (var b in r.LegalBlockers.Where(b => !b.CanBlockAttackerIds.IsDefaultOrEmpty && b.CanBlockAttackerIds.Contains(at))
                         .OrderBy(b => b.CreatureId))
                Add(mine.Where(x => x.BlockerId != b.CreatureId).Append(new BlockAssignment(b.CreatureId, at)));
        if (list.Count > Room(view).Candidates) list.RemoveRange(Room(view).Candidates, list.Count - Room(view).Candidates);
        if (list.Count < 2) return usual;
        var firsts = list.Select(b => (First)((pending, _) => new DeclareBlockersResponse(pending.RequestId, pending.PlayerIndex, b))).ToList();
        int pick = Search(firsts, view, facts, ctx);
        return pick == 0 ? usual : new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, list[pick]);
    }

    // ---------------------------------------------------------------- playing ahead

    /// <summary>
    /// The choice to make: 0 (bot v1's) unless another scores at least <see cref="Margin"/> better on the same worlds.
    /// Worlds are imagined on the calling thread; tries run on as many threads as there are and are summed in a fixed
    /// order, so the core count never changes the answer. <paramref name="fewer"/>: equal scores go to the smaller
    /// number (an attack that gains nothing is not made); what is still tied is drawn from the seat's stream.
    /// </summary>
    private int Search(List<First> choices, PlayerView view, Func<string, CardFactsView?> facts, AgentContext ctx, List<int>? fewer = null,
        List<Target?>? aims = null)
    {
        var clock = Stopwatch.StartNew();
        if (view.Battlefield.Length > HugeBoard) return 0;
        var (_, first, maxWorlds) = Room(view);
        // An open board is cheap to play ahead, so it gets more tries.
        int budget = view.Battlefield.Length <= BigBoard ? OpenTries : Tries * BigBoard / view.Battlefield.Length;
        int worldCount = Math.Min(maxWorlds, first + Math.Max(1, (budget - choices.Count * first) / Math.Min(Finalists, choices.Count)));
        var worlds = new List<ImaginedGame>(worldCount);
        ulong seed = ctx.Rng.NextU64();
        for (int w = 0; w < worldCount; w++)
        {
            var imagined = ctx.Me.Imagine(BotHardGuess.Make(view, facts, _deck!, SplitMix64.Mix(seed + (ulong)w)));
            if (imagined.Game == null) return 0;
            worlds.Add(imagined.Game);
        }
        var scores = new long?[choices.Count, worldCount];
        void Run(IReadOnlyList<(int Choice, int World)> jobs) => Parallel.ForEach(jobs,
            j => scores[j.Choice, j.World] = Try(worlds[j.World].Copy(), choices[j.Choice], view.Seat, view.TurnNumber, aims?[j.Choice]));

        var all = Enumerable.Range(0, choices.Count).ToList();
        Run(all.SelectMany(c => Enumerable.Range(0, first).Select(w => (c, w))).ToList());
        // A choice that the imagined game refused anywhere is out; bot v1's stays in.
        long Sum(int c, int upTo) => Enumerable.Range(0, upTo).Sum(w => scores[c, w] ?? 0);
        bool Sound(int c, int upTo) => Enumerable.Range(0, upTo).All(w => scores[c, w] != null);
        if (!Sound(0, first)) return 0;
        var finalists = all.Where(c => c != 0 && Sound(c, first))
            .OrderByDescending(c => Sum(c, first)).ThenBy(c => fewer?[c] ?? 0).ThenBy(c => c).Take(Finalists - 1).Prepend(0).ToList();
        Run(finalists.SelectMany(c => Enumerable.Range(first, worldCount - first).Select(w => (c, w))).ToList());

        long usual = Sum(0, worldCount);
        var better = finalists.Where(c => c != 0 && Sound(c, worldCount) && Sum(c, worldCount) - usual >= (long)Margin * worldCount).ToList();
        int pick = 0;
        if (better.Count > 0)
        {
            long top = better.Max(c => Sum(c, worldCount));
            var tied = better.Where(c => Sum(c, worldCount) == top).ToList();
            if (fewer != null) { int least = tied.Min(c => fewer[c]); tied = tied.Where(c => fewer[c] == least).ToList(); }
            pick = tied[tied.Count == 1 ? 0 : ctx.Rng.NextInt(tied.Count)];
        }
        // An attack that gains nothing: with no choice clearly better, the same score with fewer attackers wins.
        if (pick == 0 && fewer != null)
        {
            var same = finalists.Where(c => c != 0 && Sound(c, worldCount) && Sum(c, worldCount) >= usual && fewer[c] < fewer[0])
                .OrderByDescending(c => Sum(c, worldCount)).ThenBy(c => fewer[c]).ThenBy(c => c).ToList();
            if (same.Count > 0) pick = same[0];
        }
        Timings.Add((int)clock.ElapsedMilliseconds);
        return pick;
    }

    /// <summary>Plays one choice on until this seat's next turn begins; the score of the position there, or null when the
    /// imagined game refused the choice.</summary>
    private long? Try(ImaginedGame game, First first, int me, int turn, Target? aim)
    {
        var cores = new BotV1Core[game.View(me).Seats.Length];
        var facts = new Dictionary<string, CardFactsView?>(StringComparer.Ordinal);
        Func<string, CardFactsView?> factOf = d => facts.TryGetValue(d, out var f) ? f : facts[d] = game.CardFacts(d);
        BotV1Core CoreOf(int s) => cores[s] ??= new BotV1Core(_profile);
        try
        {
            var root = game.Pending!;
            var core = CoreOf(me);
            // The core reads its view from the request it decides: decide once, then answer with the choice.
            core.Decide(root, me, game.View(me), factOf, new BoardCombat(game.View(me)));
            core.Abandon();
            var answer = first(root, core);
            if (answer == null || !game.Submit(answer).Ok) return null;
            for (int i = 0; i < MaxAnswers && !game.IsOver; i++)
            {
                var req = game.Pending;
                if (req == null) break;
                int s = req.PlayerIndex;
                var c = CoreOf(s);
                DecisionResponse resp;
                bool onlyPass = req is PriorityActionRequest p && !p.MustAct && !c.FollowingPlan
                    && p.Available.All(a => a.Type is PriorityActionType.Pass or PriorityActionType.ActivateManaAbility || a.IsManaAbility);
                // A view is dear. A turn of this seat starts at its upkeep, so a bare pass later in a turn needs none.
                bool early = req is PriorityActionRequest { Step: TurnStep.Upkeep or TurnStep.Draw or TurnStep.Main1 };
                if (onlyPass && (s != me || !early)) resp = new PriorityActionResponse(req.RequestId, s, PriorityActionType.Pass, 0, 0);
                else
                {
                    var v = game.View(s);
                    if (s == me && req is PriorityActionRequest && v.ActivePlayer == me && v.TurnNumber > turn) break;
                    if (onlyPass) resp = new PriorityActionResponse(req.RequestId, s, PriorityActionType.Pass, 0, 0);
                    else resp = c.Decide(req, s, v, factOf, new BoardCombat(v));
                    if (s == me && aim != null && Aimed(req, aim) is { } aimed) { resp = aimed; aim = null; }
                }
                var result = game.Submit(resp);
                for (int attempt = 1; !result.Ok; attempt++)
                {
                    var next = attempt > 8 ? null : c.FollowUp(req, resp, attempt);
                    next ??= Fallback(req);
                    if (next == null || attempt > 9) return Score(game, me);
                    c.Abandon();
                    resp = next;
                    result = game.Submit(resp);
                }
            }
        }
        catch (AgentFailure) { }
        return Score(game, me);
    }

    private static DecisionResponse? Fallback(DecisionRequest req) => req switch
    {
        PriorityActionRequest r => new PriorityActionResponse(r.RequestId, r.PlayerIndex, PriorityActionType.Pass, 0, 0),
        DeclareAttackersRequest r => new DeclareAttackersResponse(r.RequestId, r.PlayerIndex, r.Suggested ?? ImmutableArray<AttackAssignment>.Empty),
        DeclareBlockersRequest r => new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, r.Suggested ?? ImmutableArray<BlockAssignment>.Empty),
        _ => new CancelResponse(req.RequestId, req.PlayerIndex),
    };

    /// <summary>Whole numbers: this seat's standing three times, less every living opponent's and once more the strongest's.</summary>
    private static long Score(ImaginedGame game, int me)
    {
        var v = game.View(me);
        var self = v.Seats[me];
        if (game.IsOver && game.Winner == me) return 1_000_000;
        if (self.HasLost || self.HasLeft) return -1_000_000;
        long others = 0, strongest = 0;
        foreach (var s in v.Seats)
        {
            if (s.Seat == me || s.HasLost || s.HasLeft) continue;
            long standing = Standing(game, v, s);
            others += standing;
            strongest = Math.Max(strongest, standing);
        }
        return 3 * Standing(game, v, self) - others - 3 * strongest;
    }

    private static long Standing(ImaginedGame game, PlayerView v, SeatView s)
    {
        long life = Math.Clamp(s.Life, 0, 100);
        long total = 600 + (life <= 10 ? life * 30 : 300 + (Math.Min(life, 40) - 10) * 10 + Math.Max(0, life - 40) * 3);
        int lands = 0;
        foreach (var p in v.Battlefield)
        {
            if (p.Controller != s.Seat) continue;
            bool creature = p.Types.Contains("Creature");
            int value = p.IsToken ? 0 : game.CardFacts(p.DefinitionId)?.ManaValue ?? 0;
            if (p.Types.Contains("Land") && !creature) total += ++lands <= 7 ? 40 : 10;
            else if (creature)
                total += 8L * (Math.Clamp(p.Power ?? 0, 0, 100) + Math.Clamp(p.Toughness ?? 0, 0, 100)) + 10 + 6 * value
                    + (p.CommanderKey != null ? 40 : 0);
            else total += 10 + 10 * value;
        }
        total += 18L * Math.Min(s.HandSize, 10);
        if (!s.CommanderDamageTaken.IsDefaultOrEmpty)
        {
            long worst = Math.Min(21, s.CommanderDamageTaken.Max(d => d.Amount));
            total -= worst * worst;
        }
        return total;
    }
}
