using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// A combat preview worked out from one view alone, for the games bot-hard imagines (they offer none): power, toughness,
/// damage already marked, flying, reach, menace, first and double strike, deathtouch, trample, lifelink, indestructible
/// and commander damage. Nothing else a card says is counted; the imagined game then plays the combat by the full rules.
/// </summary>
internal sealed class BoardCombat : ICombatPreview
{
    private readonly PlayerView _view;
    private readonly Dictionary<int, PermanentView> _on;

    public BoardCombat(PlayerView view)
    {
        _view = view;
        _on = view.Battlefield.ToDictionary(p => p.ObjectId);
    }

    private static bool Has(PermanentView p, string keyword) =>
        !p.Keywords.IsDefaultOrEmpty && p.Keywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));

    private static bool Creature(PermanentView p) => !p.Types.IsDefaultOrEmpty && p.Types.Contains("Creature");

    private static bool CanBlock(PermanentView blocker, PermanentView attacker) =>
        Creature(blocker) && !blocker.Tapped && (!Has(attacker, "flying") || Has(blocker, "flying") || Has(blocker, "reach"));

    public BlocksPreview PreviewBlocks(int attackingSeat, ImmutableArray<AttackAssignment> attacks)
    {
        var options = ImmutableArray.CreateBuilder<AttackerBlockOptions>();
        foreach (var at in attacks)
        {
            if (!_on.TryGetValue(at.AttackerId, out var a)) continue;
            var by = _view.Battlefield.Where(b => b.Controller == at.DefenderPlayerIndex && CanBlock(b, a))
                .Select(b => b.ObjectId).ToImmutableArray();
            options.Add(new AttackerBlockOptions(at.AttackerId, at.DefenderPlayerIndex, by, Has(a, "menace") ? 2 : 1));
        }
        return new BlocksPreview(true, null, options.ToImmutable(), ImmutableArray<PreviewFlag>.Empty);
    }

    private sealed class Fighter
    {
        public required PermanentView P;
        public int Damage;
        public bool Dead;
        public readonly List<DamageLine> Dealt = new();
        public int Power => Math.Clamp(P.Power ?? 0, 0, 1_000_000);
        public long Lethal => Math.Max(0, (long)(P.Toughness ?? 0) - Damage);
        public void Hurt(int amount, bool deadly)
        {
            if (amount <= 0) return;
            Damage = (int)Math.Min(1_000_000_000L, (long)Damage + amount);
            if (!Has(P, "indestructible") && (deadly || Damage >= (P.Toughness ?? 0))) Dead = true;
        }
    }

    public CombatPreview PreviewCombat(CombatProposal proposal)
    {
        var fighters = new SortedDictionary<int, Fighter>();
        Fighter? Of(int id)
        {
            if (fighters.TryGetValue(id, out var f)) return f;
            if (!_on.TryGetValue(id, out var p)) return null;
            return fighters[id] = new Fighter { P = p, Damage = p.Damage };
        }
        var blockers = new Dictionary<int, List<Fighter>>();
        foreach (var at in proposal.Attacks) if (Of(at.AttackerId) != null) blockers[at.AttackerId] = new List<Fighter>();
        var blocking = new HashSet<int>();
        foreach (var bl in proposal.Blocks)
        {
            if (!_on.TryGetValue(bl.BlockerId, out var b) || !_on.TryGetValue(bl.AttackerId, out var a)
                || !blockers.ContainsKey(bl.AttackerId) || !CanBlock(b, a) || !blocking.Add(bl.BlockerId))
                return Illegal("that block can't be made");
            blockers[bl.AttackerId].Add(Of(bl.BlockerId)!);
        }
        foreach (var (id, bs) in blockers)
            if (bs.Count == 1 && Has(fighters[id].P, "menace")) return Illegal("menace needs two blockers");

        int n = _view.Seats.Length;
        var taken = new int[n];
        var commander = new Dictionary<(int Seat, int Key), int>();
        var gained = new int[n];

        for (int step = 1; step <= 2; step++)
        {
            bool Strikes(Fighter f) => !f.Dead && (Has(f.P, "double_strike") || Has(f.P, "first_strike") == (step == 1));
            var blows = new List<(Fighter From, Fighter? To, int Seat, int Amount)>();
            foreach (var at in proposal.Attacks)
            {
                if (!fighters.TryGetValue(at.AttackerId, out var a)) continue;
                var bs = blockers[at.AttackerId];
                if (Strikes(a) && !a.P.NoCombatDamage && a.Power > 0)
                {
                    long left = a.Power;
                    var live = bs.Where(b => !b.Dead).ToList();
                    for (int i = 0; i < live.Count && left > 0; i++)
                    {
                        long need = Has(a.P, "deathtouch") ? 1 : live[i].Lethal;
                        long give = i == live.Count - 1 && !Has(a.P, "trample") ? left : Math.Min(left, need);
                        blows.Add((a, live[i], -1, (int)give));
                        left -= give;
                    }
                    if (left > 0 && (bs.Count == 0 || Has(a.P, "trample"))) blows.Add((a, null, at.DefenderPlayerIndex, (int)left));
                }
                foreach (var b in bs)
                    if (Strikes(b) && !a.Dead && !b.P.NoCombatDamage && b.Power > 0) blows.Add((b, a, -1, b.Power));
            }
            foreach (var (from, to, seat, amount) in blows)
            {
                if (amount <= 0) continue;
                if (to != null)
                {
                    to.Hurt(amount, Has(from.P, "deathtouch"));
                    from.Dealt.Add(new DamageLine(step, from.P.ObjectId, new Target(TargetType.Permanent, to.P.ObjectId), amount));
                }
                else if (seat >= 0 && seat < n)
                {
                    taken[seat] = (int)Math.Min(1_000_000_000L, (long)taken[seat] + amount);
                    from.Dealt.Add(new DamageLine(step, from.P.ObjectId, new Target(TargetType.Player, seat), amount));
                    if (from.P.CommanderKey is int k) commander[(seat, k)] = commander.GetValueOrDefault((seat, k)) + Math.Min(amount, 1000);
                }
                if (Has(from.P, "lifelink")) gained[from.P.Controller] = (int)Math.Min(1_000_000_000L, (long)gained[from.P.Controller] + amount);
            }
        }

        var creatures = fighters.Values.Select(f => new CreatureOutcome(f.P.ObjectId, f.P.DefinitionId, f.P.Controller,
            f.P.Power, f.P.Toughness, f.Dealt.ToImmutableArray(), ImmutableArray<DamageLine>.Empty, f.Dead,
            f.Dead ? "graveyard" : null, false, false)).ToImmutableArray();
        var players = _view.Seats.Select(s =>
        {
            long after = (long)s.Life - taken[s.Seat] + gained[s.Seat];
            bool byCommander = commander.Any(c => c.Key.Seat == s.Seat && c.Value + (s.CommanderDamageTaken.IsDefaultOrEmpty ? 0
                : s.CommanderDamageTaken.Where(d => d.CommanderKey == c.Key.Key).Sum(d => (long)d.Amount)) >= 21);
            bool lose = after <= 0 || byCommander;
            return new PlayerOutcome(s.Seat, s.Life, (int)Math.Clamp(after, -1_000_000_000L, 1_000_000_000L), taken[s.Seat], gained[s.Seat],
                ImmutableArray<CommanderDamageView>.Empty, s.PoisonCounters, lose, lose ? "combat" : null, false);
        }).ToImmutableArray();
        return new CombatPreview(true, null, 0, creatures, players, ImmutableArray<PreviewChoice>.Empty, ImmutableArray<PreviewFlag>.Empty, true);
    }

    private static CombatPreview Illegal(string why) => new(false, why, 0, ImmutableArray<CreatureOutcome>.Empty,
        ImmutableArray<PlayerOutcome>.Empty, ImmutableArray<PreviewChoice>.Empty, ImmutableArray<PreviewFlag>.Empty, true);
}
