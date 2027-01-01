using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// The engine's combat preview as bot v1 reads it (PlayerApi 1.5.0 §4c; docs/BOT_V1.md §5). The agent hands its seat's
/// own <see cref="PlayerSeat"/>; the tests hand a stub. The preview never changes the game (engine I24).
/// </summary>
public interface ICombatPreview
{
    CombatPreview PreviewCombat(CombatProposal proposal);
    BlocksPreview PreviewBlocks(int attackingSeat, ImmutableArray<AttackAssignment> attacks);
}

/// <summary>The seat's own preview: what <see cref="PlayerSeat"/> answers for this seat.</summary>
public sealed class SeatCombatPreview : ICombatPreview
{
    private readonly PlayerSeat _seat;
    public SeatCombatPreview(PlayerSeat seat) => _seat = seat;
    public CombatPreview PreviewCombat(CombatProposal proposal) => _seat.PreviewCombat(proposal);
    public BlocksPreview PreviewBlocks(int attackingSeat, ImmutableArray<AttackAssignment> attacks) => _seat.PreviewBlocks(attackingSeat, attacks);
}

/// <summary>No preview (hand-built tests of non-combat rules): any call is a test bug.</summary>
public sealed class NoCombatPreview : ICombatPreview
{
    public static readonly NoCombatPreview Instance = new();
    public CombatPreview PreviewCombat(CombatProposal proposal) => throw new AgentFailure("bot-v1: no combat preview in this test");
    public BlocksPreview PreviewBlocks(int attackingSeat, ImmutableArray<AttackAssignment> attacks) => throw new AgentFailure("bot-v1: no combat preview in this test");
}

/// <summary>
/// What bot v1 decided in its last combat decision and why (tests and in-game checks read it; nothing reads it to play).
/// </summary>
public sealed class CombatTrace
{
    public bool Attack;
    public int? Defender;
    /// <summary>Attack: each offered attacker's worst gain over the previewed blocks (null: unknown or past the cap).</summary>
    public SortedDictionary<int, int?> WorstGain { get; } = new();
    /// <summary>Attack: candidates removed by the keep-blockers-home check, in removal order.</summary>
    public List<int> KeptHome { get; } = new();
    /// <summary>Attack: whether the last keep-home preview said bot v1 survives (null: no threat or not previewed).</summary>
    public bool? KeepHomeAlive;
    /// <summary>Attack (v1.1 R1): the threat's full attack kills bot v1 even with every candidate home, so the check
    /// kept nobody home.</summary>
    public bool KeepHomeHopeless;
    /// <summary>Attack (v1.1 R2): attackers the unblocked preview shows leaving the battlefield (spent either way).</summary>
    public List<int> OneShot { get; } = new();
    /// <summary>Block: whether the no-block preview said bot v1 would lose (unknown counts as lose).</summary>
    public bool LethalWithoutBlocks;
    public List<(int Blocker, int Attacker)> Chumps { get; } = new();
    public List<(int Blocker, int Attacker, bool AttackerDies, bool BlockerDies)> ValueBlocks { get; } = new();
    public SortedDictionary<int, int> MinimumBlockers { get; } = new();
    public int Previews;
    public bool CapHit;
}

public sealed partial class BotV1Core
{
    private ICombatPreview _preview = NoCombatPreview.Instance;
    private int _previews;
    private CombatTrace _trace = new();

    /// <summary>The last combat decision's trace.</summary>
    public CombatTrace LastCombat => _trace;

    private static readonly string[] UnknownFlags = { "Unexpected", "Budget" };

    /// <summary>A preview counts as unknown when it is not legal, not complete, or flagged Unexpected or Budget (ruling
    /// step 2b §2): bot v1 then takes the safer side.</summary>
    public static bool Unknown(CombatPreview p) =>
        !p.Legal || !p.Complete || (!p.Flags.IsDefaultOrEmpty && p.Flags.Any(f => UnknownFlags.Contains(f.Kind)));

    private bool CapLeft(int reserve = 0) => _previews + reserve < Profile.MaxPreviewsPerDecision;

    private CombatPreview? RunPreview(CombatProposal p)
    {
        if (!CapLeft()) { _trace.CapHit = true; return null; }
        _previews++;
        _trace.Previews++;
        Coverage.PreviewCalls++;
        var r = _preview.PreviewCombat(p);
        if (!r.Flags.IsDefaultOrEmpty)
            foreach (var f in r.Flags) Coverage.PreviewFlags[f.Kind] = Coverage.PreviewFlags.TryGetValue(f.Kind, out var c) ? c + 1 : 1;
        if (Unknown(r)) Coverage.PreviewUnknown++;
        return r;
    }

    private BlocksPreview? RunBlocks(int attackingSeat, ImmutableArray<AttackAssignment> attacks)
    {
        if (!CapLeft()) { _trace.CapHit = true; return null; }
        _previews++;
        _trace.Previews++;
        Coverage.PreviewCalls++;
        var r = _preview.PreviewBlocks(attackingSeat, attacks);
        if (!r.Flags.IsDefaultOrEmpty)
            foreach (var f in r.Flags) Coverage.PreviewFlags[f.Kind] = Coverage.PreviewFlags.TryGetValue(f.Kind, out var c) ? c + 1 : 1;
        return r;
    }

    private static bool Gone(CombatPreview p, int objectId) =>
        p.Creatures.FirstOrDefault(c => c.ObjectId == objectId) is { } c && (c.Dies || c.LeftBattlefieldTo != null);

    private PlayerOutcome? Me(CombatPreview p) => p.Players.FirstOrDefault(x => x.Seat == _seat);

    /// <summary>§5: value of what leaves on their side − value of what leaves on ours (values from bot v1's own view).</summary>
    public int Gain(CombatPreview p)
    {
        int g = 0;
        foreach (var c in p.Creatures)
        {
            if (!(c.Dies || c.LeftBattlefieldTo != null)) continue;
            int v = Permanent(c.ObjectId) is { } pv ? PermanentValue(pv) : 0;
            g = Total(new[] { g, c.Controller == _seat ? -v : v });
        }
        return g;
    }

    private static int DamageTo(CombatPreview p, int seat) => p.Players.FirstOrDefault(x => x.Seat == seat)?.CombatDamageTaken ?? 0;

    private int DamageToMe(CombatPreview p, int attackerId) =>
        p.Creatures.FirstOrDefault(c => c.ObjectId == attackerId) is { } c && !c.Dealt.IsDefaultOrEmpty
            ? c.Dealt.Where(d => d.Recipient.Type == TargetType.Player && d.Recipient.Id == _seat).Aggregate(0, (t, d) => Total(new[] { t, d.Amount })) : 0;

    /// <summary>§5 step 1 (attackTarget mostThreatening): opponents still in the game, most total power on the
    /// battlefield first (commander included), then highest life, then next seat in turn order.</summary>
    public List<int> OpponentOrder()
    {
        int n = _view.Seats.Length;
        return _view.Seats
            .Where(s => s.Seat != _seat && !s.HasLost && !s.HasLeft)
            .OrderByDescending(s => _view.Battlefield.Where(x => x.Controller == s.Seat && IsCreature(x)).Sum(x => (long)(x.Power ?? 0)))
            .ThenByDescending(s => s.Life)
            .ThenBy(s => (s.Seat - _seat + n) % n)
            .Select(s => s.Seat).ToList();
    }

    // ---------------------------------------------------------------- attacking (§5)

    private DeclareAttackersResponse Attack(DeclareAttackersRequest r)
    {
        _previews = 0;
        _trace = new CombatTrace { Attack = true };
        Coverage.CombatDecisions++;
        var order = OpponentOrder();
        var attackable = new HashSet<int>(r.LegalAttackers.Where(a => !a.CanAttackPlayerIndices.IsDefaultOrEmpty).SelectMany(a => a.CanAttackPlayerIndices));
        _trace.Defender = order.Where(attackable.Contains).Select(x => (int?)x).FirstOrDefault();
        // Creatures that must attack (508.1d) are no candidates: they are in every proposal, to their best player.
        var forced = Forced(r, order);
        var forcedIds = forced.Select(a => a.AttackerId).ToHashSet();
        // The keep-home check needs one preview per candidate plus one: kept back from the attack stage's budget.
        int reserve = r.LegalAttackers.Length + 1;
        var cands = new List<(int Id, int Defender)>();
        foreach (var a in r.LegalAttackers)
        {
            if (a.CanAttackPlayerIndices.IsDefaultOrEmpty || forcedIds.Contains(a.CreatureId)) continue;
            int usual = order.Where(d => a.CanAttackPlayerIndices.Contains(d)).Select(d => (int?)d).FirstOrDefault() ?? a.CanAttackPlayerIndices[0];
            // The monarch first (one hit takes the crown, CR 726.2), the usual player when that attack is refused.
            var defenders = _view.Monarch is int m && m != usual && a.CanAttackPlayerIndices.Contains(m) ? new[] { m, usual } : new[] { usual };
            var me = Permanent(a.CreatureId);
            // A commander goes first for the opponent its damage can finish (903.10a).
            if (me?.CommanderKey != null && order.Where(d => a.CanAttackPlayerIndices.Contains(d)
                    && CommanderTaken(d, me) + CombatHit(me) >= LethalCommanderDamage).Select(d => (int?)d).FirstOrDefault() is int finish)
                defenders = defenders.Where(d => d != finish).Prepend(finish).ToArray();
            foreach (var def in defenders)
            {
                var att = new AttackAssignment(a.CreatureId, def);
                var attacks = forced.Add(att);
                int? worst = null;
                bool known = true, commanderSafe = true;
                if (!CapLeft(reserve)) { _trace.CapHit = true; _trace.WorstGain[a.CreatureId] = null; break; }
                var bp = RunBlocks(_seat, attacks);
                var opt = bp is { Legal: true } ? bp.Attackers.FirstOrDefault(x => x.AttackerId == a.CreatureId) : null;
                if (bp == null || !bp.Legal) known = false;
                // Single blocks only (declared simplification): a "N or more" attacker meets no single block.
                var blockers = opt == null || opt.MinimumBlockers > 1 || opt.CanBeBlockedBy.IsDefaultOrEmpty
                    ? new List<int>() : opt.CanBeBlockedBy.OrderBy(x => x).ToList();
                // v1.1 R2: an attacker the unblocked preview shows leaving is spent whenever it deals damage, so its own
                // leaving is no loss in any outcome (the first option previewed is always the unblocked one).
                bool oneShot = false;
                var options = new List<int?> { null };
                options.AddRange(blockers.Select(b => (int?)b));
                foreach (var b in options)
                {
                    if (!known) break;
                    if (!CapLeft(reserve)) { _trace.CapHit = true; known = false; break; }
                    var blocks = b is int bid ? ImmutableArray.Create(new BlockAssignment(bid, a.CreatureId)) : ImmutableArray<BlockAssignment>.Empty;
                    var pv = RunPreview(new CombatProposal(_seat, attacks, blocks, ImmutableArray<BlockerOrderProposal>.Empty));
                    if (pv == null) { known = false; break; }
                    if (b != null && !pv.Legal && pv.Complete) continue;   // that single block can't be made: no outcome to fear
                    if (Unknown(pv)) { known = false; break; }
                    if (b == null && me != null && Gone(pv, a.CreatureId)) { oneShot = true; if (!_trace.OneShot.Contains(a.CreatureId)) _trace.OneShot.Add(a.CreatureId); }
                    int gain = Total(new[] { Gain(pv), b == null ? DamageTo(pv, def) : 0,
                        oneShot && me != null && Gone(pv, a.CreatureId) ? PermanentValue(me) : 0 });
                    worst = worst is int w ? Math.Min(w, gain) : gain;
                    if (me != null && IsOwnCommander(me) && Gone(pv, a.CreatureId)) commanderSafe = false;
                }
                _trace.WorstGain[a.CreatureId] = known ? worst : null;
                if (known && worst is int wg && wg >= -Profile.Aggression && commanderSafe) { cands.Add((a.CreatureId, def)); break; }
            }
        }
        KeepBlockersHome(cands, forcedIds);
        var list = forced.AddRange(cands.Select(c => new AttackAssignment(c.Id, c.Defender)));
        return new DeclareAttackersResponse(r.RequestId, r.PlayerIndex, list);
    }

    private ImmutableArray<AttackAssignment> Forced(DeclareAttackersRequest r, List<int> order)
    {
        var suggested = r.Suggested ?? ImmutableArray<AttackAssignment>.Empty;
        if (r.MustAttackTogether != null) return suggested;
        var forced = ImmutableArray.CreateBuilder<AttackAssignment>();
        foreach (var a in r.LegalAttackers)
        {
            if (a.MustAttack is not { } must || must.IsDefaultOrEmpty) continue;
            var free = order.Where(d => must.Contains(d))
                .Select(d => new AttackAssignment(a.CreatureId, d))
                .Where(x => AttackCosts.Free(r, ImmutableArray.Create(x)).Contains(x)).ToList();
            if (free.Count > 0) forced.Add(free[0]);
            else forced.AddRange(suggested.Where(s => s.AttackerId == a.CreatureId));
        }
        return forced.ToImmutable();
    }

    /// <summary>§5 step 3 (threatModel largestOpponent): the opponent with the most power attacks with every creature;
    /// bot v1's untapped creatures that don't attack (and vigilance attackers) each block the attacker with the most
    /// power it can block. While that preview says bot v1 would lose (or can't tell), the lowest-value candidate stays
    /// home.</summary>
    private void KeepBlockersHome(List<(int Id, int Defender)> cands, HashSet<int> forced)
    {
        if (cands.Count == 0) return;
        var threat = OpponentOrder().FirstOrDefault(-1);
        if (threat < 0) return;
        // A creature the bot itself goaded attacks someone else while it can (701.15b).
        bool elsewhere = OpponentOrder().Any(o => o != threat);
        var theirs = _view.Battlefield.Where(x => x.Controller == threat && IsCreature(x) && !Has(x.Keywords, "defender")
                && !(elsewhere && x.GoadedBy is { } g && g.Contains(_seat)))
            .OrderBy(x => x.ObjectId).ToList();
        if (theirs.Count == 0) return;
        var attacks = theirs.Select(x => new AttackAssignment(x.ObjectId, _seat)).ToImmutableArray();
        bool first = true;
        bool? allHomeAlive = null;
        while (cands.Count > 0)
        {
            bool? alive = KeepHomeAlive(threat, attacks, cands, forced);
            if (first && alive == false)
            {
                // v1.1 R1: keeping attackers home only counts if it saves bot v1. With every candidate home and the
                // threat still killing it (a known preview), nobody stays home on this check's account.
                first = false;
                bool? allHome = KeepHomeAlive(threat, attacks, new List<(int Id, int Defender)>(), forced, unknownLoses: false);
                if (allHome == false) { _trace.KeepHomeAlive = false; _trace.KeepHomeHopeless = true; return; }
                if (allHome == null) alive = null;
                allHomeAlive = allHome;
            }
            first = false;
            _trace.KeepHomeAlive = alive;
            if (alive == true) break;
            var drop = cands.OrderBy(c => Permanent(c.Id) is { } p ? PermanentValue(p) : 0).ThenBy(c => c.Id).First();
            cands.Remove(drop);
            _trace.KeptHome.Add(drop.Id);
            if (alive == null)
            {
                // Past the cap: the safer side is to keep every candidate home.
                foreach (var c in cands) _trace.KeptHome.Add(c.Id);
                cands.Clear();
            }
        }
        // Everyone home: that is the board the all-home check already previewed.
        if (cands.Count == 0 && allHomeAlive == true) _trace.KeepHomeAlive = true;
        KeepTheCrown(threat, attacks, cands, forced);
    }

    /// <summary>The monarch draws a card each turn and loses the crown to one combat hit (CR 726.2): up to two more
    /// attackers stay home, lowest value first, when that keeps the threat's attack from connecting.</summary>
    private void KeepTheCrown(int threat, ImmutableArray<AttackAssignment> attacks, List<(int Id, int Defender)> cands, HashSet<int> forced)
    {
        if (_view.Monarch != _seat || cands.Count == 0) return;
        var rest = new List<(int Id, int Defender)>(cands);
        var drops = new List<int>();
        while (true)
        {
            if (KeepHomeAlive(threat, attacks, rest, forced, unknownLoses: false, keepCrown: true) == true) break;
            if (drops.Count == 2 || rest.Count == 0) return;
            var drop = rest.OrderBy(c => Permanent(c.Id) is { } p ? PermanentValue(p) : 0).ThenBy(c => c.Id).First();
            rest.Remove(drop);
            drops.Add(drop.Id);
        }
        cands.RemoveAll(c => drops.Contains(c.Id));
        _trace.KeptHome.AddRange(drops);
    }

    private bool? KeepHomeAlive(int threat, ImmutableArray<AttackAssignment> attacks, List<(int Id, int Defender)> cands,
        HashSet<int> forced, bool unknownLoses = true, bool keepCrown = false)
    {
        var attacking = new HashSet<int>(cands.Select(c => c.Id).Concat(forced));
        var mine = _view.Battlefield.Where(x => x.Controller == _seat && IsCreature(x) && !x.Tapped
            && (!attacking.Contains(x.ObjectId) || Has(x.Keywords, "vigilance"))).OrderBy(x => x.ObjectId).ToList();
        var bp = RunBlocks(threat, attacks);
        if (bp == null) return null;
        if (!bp.Legal) return unknownLoses ? false : null;
        var blocks = ImmutableArray.CreateBuilder<BlockAssignment>();
        var taken = new HashSet<int>();
        foreach (var b in mine)
        {
            // v1.1 R3: the attacker with the most power that no other blocker has taken yet; only when every attacker
            // it can block is taken does it join one (1.0.0 sent every blocker at the same biggest attacker).
            var target = bp.Attackers
                .Where(o => o.MinimumBlockers <= 1 && !o.CanBeBlockedBy.IsDefaultOrEmpty && o.CanBeBlockedBy.Contains(b.ObjectId))
                .Select(o => Permanent(o.AttackerId)).Where(p => p != null)
                .OrderBy(p => taken.Contains(p!.ObjectId) ? 1 : 0)
                .ThenByDescending(p => p!.Power ?? 0).ThenBy(p => p!.ObjectId).FirstOrDefault();
            if (target != null) { blocks.Add(new BlockAssignment(b.ObjectId, target.ObjectId)); taken.Add(target.ObjectId); }
        }
        var pv = RunPreview(new CombatProposal(threat, attacks, blocks.ToImmutable(), ImmutableArray<BlockerOrderProposal>.Empty));
        if (pv == null) return null;
        if (Unknown(pv) || Me(pv) is not { } me) return unknownLoses ? false : null;
        return !me.WouldLose && (!keepCrown || me.CombatDamageTaken == 0);
    }

    // ---------------------------------------------------------------- blocking (§5)

    /// <summary>The damage an attacker would deal to bot v1: from the preview, else its power.</summary>
    private int Incoming(CombatPreview? p, int attackerId) =>
        p != null && !Unknown(p) ? DamageToMe(p, attackerId) : Permanent(attackerId) is { } a ? CombatHit(a) : 0;

    private DeclareBlockersResponse Block(DeclareBlockersRequest r)
    {
        _previews = 0;
        _trace = new CombatTrace { Attack = false };
        Coverage.CombatDecisions++;
        var none = new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<BlockAssignment>.Empty);
        if (r.Attackers.IsDefaultOrEmpty || r.LegalBlockers.IsDefaultOrEmpty) return none;
        int attackingSeat = r.Attackers[0].AttackingPlayerIndex;
        // The proposal names exactly the attacks declared (§4c), at every player.
        var attacks = _view.Battlefield.Where(x => x.AttackingPlayer != null).OrderBy(x => x.ObjectId)
            .Select(x => new AttackAssignment(x.ObjectId, x.AttackingPlayer!.Value) { PlaneswalkerId = x.AttackingPlaneswalker }).ToImmutableArray();
        var bp = RunBlocks(attackingSeat, attacks);
        foreach (var a in r.Attackers)
        {
            var opt = bp is { Legal: true } ? bp.Attackers.FirstOrDefault(o => o.AttackerId == a.AttackerId) : null;
            // Without an answer, menace is read from the derived keywords (702.111b).
            int min = opt?.MinimumBlockers ?? (Permanent(a.AttackerId) is { } p && Has(p.Keywords, "menace") ? 2 : 1);
            _trace.MinimumBlockers[a.AttackerId] = min;
        }
        var atMe = r.Attackers.Select(a => a.AttackerId).Where(id => _trace.MinimumBlockers[id] <= 1).OrderBy(x => x).ToList();
        var canBlock = r.LegalBlockers.ToDictionary(b => b.CreatureId, b => b.CanBlockAttackerIds.IsDefaultOrEmpty ? new HashSet<int>() : new HashSet<int>(b.CanBlockAttackerIds));
        var blocks = new List<BlockAssignment>();
        var used = new HashSet<int>();
        var blocked = new HashSet<int>();
        CombatPreview? Preview(IEnumerable<BlockAssignment> bs) =>
            RunPreview(new CombatProposal(attackingSeat, attacks, bs.ToImmutableArray(), ImmutableArray<BlockerOrderProposal>.Empty));
        bool Loses(CombatPreview? p) => p == null || Unknown(p) || Me(p) is not { } me || me.WouldLose;

        // 1. Chump only to survive.
        var pv = Preview(blocks);
        bool lose = Loses(pv);
        _trace.LethalWithoutBlocks = lose;
        while (lose && pv != null)
        {
            var last = pv;
            var next = atMe.Where(a => !blocked.Contains(a))
                .Select(a => (Attacker: a, Dmg: Incoming(last, a)))
                // A commander that would reach 21 is stopped before the biggest damage (903.10a), with bot v1's own
                // commander if nothing else can.
                .Select(x => (x.Attacker, x.Dmg, Finishes: Permanent(x.Attacker) is { } ap && ap.CommanderKey != null
                    && CommanderTaken(_seat, ap) + x.Dmg >= LethalCommanderDamage))
                .OrderByDescending(x => x.Finishes).ThenByDescending(x => x.Dmg).ThenBy(x => x.Attacker)
                .Select(x => (x.Attacker, Blocker: canBlock.Where(kv => !used.Contains(kv.Key) && kv.Value.Contains(x.Attacker))
                    .Select(kv => Permanent(kv.Key)).Where(p => p != null && (x.Finishes || !IsOwnCommander(p)))
                    .OrderBy(p => IsOwnCommander(p!)).ThenBy(p => PermanentValue(p!)).ThenBy(p => p!.ObjectId)
                    .Select(p => (int?)p!.ObjectId).FirstOrDefault()))
                .FirstOrDefault(x => x.Blocker != null);
            if (next.Blocker is not int chump) break;
            blocks.Add(new BlockAssignment(chump, next.Attacker));
            used.Add(chump);
            blocked.Add(next.Attacker);
            _trace.Chumps.Add((chump, next.Attacker));
            pv = Preview(blocks);
            lose = Loses(pv);
        }

        // 2. Value blocks: kills it and survives first, then trades where the attacker is worth more, then a blocker given
        // up to keep a commander from nearing 21. A commander counts its threat (§20) on top of its value.
        while (true)
        {
            (int Cat, int Gain, int A, int B, bool AD, bool BD)? best = null;
            bool stop = false;
            foreach (var a in atMe)
            {
                if (blocked.Contains(a)) continue;
                foreach (var b in canBlock.Keys.OrderBy(x => x))
                {
                    if (used.Contains(b) || !canBlock[b].Contains(a)) continue;
                    var p = Preview(blocks.Append(new BlockAssignment(b, a)));
                    if (p == null) { stop = true; break; }
                    if (Unknown(p)) continue;
                    bool ad = Gone(p, a), bd = Gone(p, b);
                    if (Permanent(b) is { } bv && IsOwnCommander(bv) && bd) continue;   // the commander blocks only when it survives
                    int va = Permanent(a) is { } x ? PermanentValue(x) : 0, vb = Permanent(b) is { } y ? PermanentValue(y) : 0;
                    int threat = Permanent(a) is { } ap && DamageToMe(p, a) < Incoming(pv, a) ? CommanderThreat(ap) : 0;
                    int cat = ad && !bd ? 3 : ad && bd && va + threat > vb ? 2 : threat > vb ? 1 : 0;
                    if (cat == 0) continue;
                    int g = Gain(p) + threat;
                    if (best is not { } cur || cat > cur.Cat || (cat == cur.Cat && (g > cur.Gain || (g == cur.Gain && (a < cur.A || (a == cur.A && b < cur.B))))))
                        best = (cat, g, a, b, ad, bd);
                }
                if (stop) break;
            }
            if (best is not { } pick) break;
            blocks.Add(new BlockAssignment(pick.B, pick.A));
            used.Add(pick.B);
            blocked.Add(pick.A);
            _trace.ValueBlocks.Add((pick.B, pick.A, pick.AD, pick.BD));
            if (stop) break;
        }
        return new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, blocks.ToImmutableArray());
    }
}
