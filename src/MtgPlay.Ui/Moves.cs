using System.Text.Json;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// The computer players' moves, for the page to show one at a time (ruling PLAY-2027-01-01-play-speed). A move is what
/// changed between two consecutive views of the human seat: a land arriving, a spell cast, an ability activated, a
/// triggered ability leaving the stack, attackers, blockers. Only that seat's view is read (P2), and nothing here
/// answers a request or goes into a record, so the game is the same at every speed (P3, P6). The page says with each
/// answer whether it will show moves; when it will not, none are kept.
/// </summary>
public sealed class Moves
{
    // Past these a move is still listed, but without its own picture of the table: the page keeps the one before.
    private const int MaxViews = 100, MaxBoard = 600, MaxMoves = 500;

    public sealed record Aim(TargetType Type, int Id, string? Def);

    public sealed class Item
    {
        public required string Def;
        public int N = 1;
        public readonly List<int> Oids = new();
        public readonly List<Aim> Targets = new();
    }

    public sealed class Move
    {
        public long Seq;
        public int Turn, Seat;
        /// <summary>land · spell · copy · ability · trigger · attack · block.</summary>
        public required string Kind;
        public string? Description;
        public readonly List<Item> Items = new();
        public int LogTotal;
        public byte[]? View;
        /// <summary>Equal for identical triggers of one turn, targets included, so that the page need not stop at the
        /// next one again.</summary>
        public string? Key => Kind == "trigger"
            ? string.Join("|", Turn, Seat, Items[0].Def, Description, string.Join(",", Items[0].Targets.Select(t => t.Type + ":" + t.Id)))
            : null;
    }

    private readonly List<Move> _moves = new();
    private PlayerView? _prev;
    private long _seq;
    private int _views;

    /// <summary>Whether the page will show the moves (off at Instant and while skipping).</summary>
    public bool Watch { get; private set; }
    public IReadOnlyList<Move> List => _moves;
    public long LastSeq => _seq;
    /// <summary>How often the seat's view was read for the moves (tests: never while they are not watched).</summary>
    public int Reads { get; private set; }

    /// <summary>The human is about to answer (or a game starts): the moves of before are done with. When the moves were
    /// not watched until now, the table as it is before the answer is read once, to compare with.</summary>
    public void Begin(bool watch, PlayerSeat? seat = null)
    {
        Watch = watch; _moves.Clear(); _views = 0;
        if (!watch) _prev = null;
        else if (_prev == null && seat != null) _prev = Read(seat);
    }

    private PlayerView Read(PlayerSeat seat) { Reads++; return seat.View(); }

    /// <summary>A new game: nothing to compare with.</summary>
    public void NewGame(bool watch) { _prev = null; Begin(watch); }

    public void Observe(PlayerSeat seat, int logTotal)
    {
        if (!Watch) return;
        var v = Read(seat);
        var before = _prev;
        _prev = v;
        if (before == null || v.Status.IsPreGame) return;
        var changed = Add(before, v);
        if (changed.Count == 0) return;
        byte[]? picture = null;
        foreach (var m in changed)
        {
            m.LogTotal = logTotal;
            if (v.Battlefield.Length > MaxBoard || (m.View == null && _views >= MaxViews)) continue;
            if (m.View == null) _views++;
            m.View = picture ??= Picture(seat);
        }
        while (_moves.Count > MaxMoves) _moves.RemoveAt(0);
    }

    private static byte[] Picture(PlayerSeat seat)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            HumanSeatView.Write(w, seat);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>The moves that are new, or changed, between two views of one seat; they are added to the list.</summary>
    public List<Move> Add(PlayerView a, PlayerView b)
    {
        int me = b.Seat;
        var changed = new List<Move>();
        var oldBf = a.Battlefield.ToDictionary(p => p.ObjectId);
        var newBf = b.Battlefield.ToDictionary(p => p.ObjectId);
        var oldStack = a.Stack.ToDictionary(s => s.StackId);
        var newStack = b.Stack.Select(s => s.StackId).ToHashSet();

        string? DefOf(TargetType type, int id)
        {
            if (type == TargetType.Player) return null;
            if (type == TargetType.StackItem)
                return (b.Stack.FirstOrDefault(s => s.StackId == id) ?? a.Stack.FirstOrDefault(s => s.StackId == id))?.DefinitionId;
            if (newBf.TryGetValue(id, out var p) || oldBf.TryGetValue(id, out p)) return p.DefinitionId;
            foreach (var v in new[] { b, a })
            {
                foreach (var c in v.Seats.SelectMany(s => s.Graveyard)) if (c.ObjectId == id) return c.DefinitionId;
                foreach (var c in v.Exile) if (c.ObjectId == id) return c.DefinitionId;
            }
            return null;
        }
        IEnumerable<Aim> Aims(StackItemView s) =>
            s.Targets.IsDefaultOrEmpty ? Enumerable.Empty<Aim>() : s.Targets.Select(t => new Aim(t.Type, t.Id, DefOf(t.Type, t.Id)));
        Move New(string kind, int seat, string? description)
        {
            var m = new Move { Seq = ++_seq, Turn = b.TurnNumber, Seat = seat, Kind = kind, Description = description };
            _moves.Add(m);
            changed.Add(m);
            return m;
        }

        // A trigger is a move when it leaves the stack; its targets are the ones it had there.
        foreach (var s in a.Stack.Where(s => s.Kind == StackItemKind.TriggeredAbility && s.Controller != me && !newStack.Contains(s.StackId)))
        {
            var last = _moves.Count > 0 ? _moves[^1] : null;
            if (last != null && last.Kind == "trigger" && last.Seat == s.Controller && last.Turn == b.TurnNumber
                && last.Items[0].Def == s.DefinitionId && last.Description == s.Description && last.Items[0].Targets.SequenceEqual(Aims(s)))
            {
                // Identical triggers, with the same targets, are one move.
                last.Items[0].N++;
                last.Seq = ++_seq;
                changed.Add(last);
                continue;
            }
            var item = new Item { Def = s.DefinitionId };
            item.Targets.AddRange(Aims(s));
            New("trigger", s.Controller, s.Description).Items.Add(item);
        }

        var spellsLeaving = a.Stack.Where(s => s.Kind == StackItemKind.Spell && !newStack.Contains(s.StackId))
            .Select(s => s.DefinitionId).ToList();
        foreach (var p in b.Battlefield)
        {
            if (oldBf.ContainsKey(p.ObjectId) || p.Controller == me || p.IsToken || !p.Types.Contains("Land")) continue;
            if (spellsLeaving.Remove(p.DefinitionId)) continue;
            var m = _moves.Count > 0 && _moves[^1].Kind == "land" && _moves[^1].Seat == p.Controller && _moves[^1].Items[0].Def == p.DefinitionId
                ? _moves[^1] : null;
            if (m != null) { m.Items[0].N++; m.Items[0].Oids.Add(p.ObjectId); m.Seq = ++_seq; changed.Add(m); continue; }
            var item = new Item { Def = p.DefinitionId };
            item.Oids.Add(p.ObjectId);
            New("land", p.Controller, null).Items.Add(item);
        }

        foreach (var s in b.Stack.Where(s => s.Controller != me && s.Kind != StackItemKind.TriggeredAbility))
        {
            if (!oldStack.TryGetValue(s.StackId, out var was))
            {
                var item = new Item { Def = s.DefinitionId };
                item.Oids.Add(s.StackId);
                item.Targets.AddRange(Aims(s));
                New(s.Kind != StackItemKind.Spell ? "ability" : s.IsCopy ? "copy" : "spell", s.Controller, s.Description).Items.Add(item);
            }
            // Targets chosen after it went on the stack (601.2c) are added to its move.
            else if (_moves.FirstOrDefault(m => m.Kind is "spell" or "copy" or "ability" && m.Items[0].Oids.Contains(s.StackId)) is { } m
                && (!Aims(s).SequenceEqual(m.Items[0].Targets) || m.Description != s.Description))
            {
                m.Items[0].Targets.Clear();
                m.Items[0].Targets.AddRange(Aims(s));
                m.Description = s.Description;
                changed.Add(m);
            }
        }

        var attackers = b.Battlefield.Where(p => p.Controller != me && p.AttackingPlayer != null
            && !(oldBf.TryGetValue(p.ObjectId, out var q) && q.AttackingPlayer == p.AttackingPlayer));
        foreach (var group in attackers.GroupBy(p => p.Controller))
        {
            var m = New("attack", group.Key, null);
            foreach (var p in group)
            {
                var aim = p.AttackingPlaneswalker is int walker
                    ? new Aim(TargetType.Permanent, walker, DefOf(TargetType.Permanent, walker))
                    : new Aim(TargetType.Player, p.AttackingPlayer!.Value, null);
                Put(m, p, new[] { aim });
            }
        }
        var blockers = b.Battlefield.Where(p => p.Controller != me && !p.BlockingAttackers.IsDefaultOrEmpty
            && !(oldBf.TryGetValue(p.ObjectId, out var q) && !q.BlockingAttackers.IsDefaultOrEmpty));
        foreach (var group in blockers.GroupBy(p => p.Controller))
        {
            var m = New("block", group.Key, null);
            foreach (var p in group)
                Put(m, p, p.BlockingAttackers.Select(id => new Aim(TargetType.Permanent, id, DefOf(TargetType.Permanent, id))));
        }
        return changed;
    }

    // Identical creatures doing the same thing share one line of the move.
    private static void Put(Move m, PermanentView p, IEnumerable<Aim> aims)
    {
        var list = aims.ToList();
        var item = m.Items.FirstOrDefault(i => i.Def == p.DefinitionId
            && i.Targets.Select(t => (t.Type, t.Def, Seat: t.Type == TargetType.Player ? t.Id : 0))
                .SequenceEqual(list.Select(t => (t.Type, t.Def, Seat: t.Type == TargetType.Player ? t.Id : 0))));
        if (item == null) { item = new Item { Def = p.DefinitionId, N = 0 }; m.Items.Add(item); }
        item.N++;
        item.Oids.Add(p.ObjectId);
        item.Targets.AddRange(list.Where(t => !item.Targets.Contains(t)).ToList());
    }

    /// <summary>Writes "moveSeq" and "moves" into the object <paramref name="w"/> is in.</summary>
    public void Write(Utf8JsonWriter w)
    {
        w.WriteNumber("moveSeq", _seq);
        w.WriteStartArray("moves");
        foreach (var m in _moves)
        {
            w.WriteStartObject();
            w.WriteNumber("seq", m.Seq);
            w.WriteNumber("turn", m.Turn);
            w.WriteNumber("seat", m.Seat);
            w.WriteString("kind", m.Kind);
            if (m.Description != null) w.WriteString("description", m.Description);
            if (m.Key != null) w.WriteString("key", m.Key);
            w.WriteNumber("logTotal", m.LogTotal);
            w.WriteStartArray("items");
            foreach (var i in m.Items)
            {
                w.WriteStartObject();
                w.WriteString("def", i.Def);
                w.WriteNumber("n", i.N);
                w.WriteStartArray("oids");
                foreach (var id in i.Oids) w.WriteNumberValue(id);
                w.WriteEndArray();
                w.WriteStartArray("targets");
                foreach (var t in i.Targets)
                {
                    w.WriteStartObject();
                    w.WriteString("type", t.Type.ToString());
                    w.WriteNumber(t.Type == TargetType.Player ? "seat" : t.Type == TargetType.StackItem ? "sid" : "oid", t.Id);
                    if (t.Def != null) w.WriteString("def", t.Def);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (m.View != null) { w.WritePropertyName("view"); w.WriteRawValue(m.View); }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
