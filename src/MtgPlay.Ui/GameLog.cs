using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// The game log (ruling PLAY-2026-12-12-ui-slice2 §2): lines for what changed between two consecutive views of the
/// human seat, taken after every engine step. Built only from that seat's <see cref="PlayerSeat"/> (P2): its View() and
/// the CardFacts of the definitions those views name, read when the view names them. An approximation: the engine's
/// seat-filtered event history (Play O-12a) is not on the surface yet, so who caused a change is said only where the
/// view says it, and several things in one step may be grouped. No clock; the same game gives the same lines (P3).
///
/// A line is a list of parts: text, a card (its definition id; the page shows its name and its text on a click) or a
/// seat (the page shows "you" or the deck's name). No object id is written, so no hidden id can reach the page here.
/// </summary>
public sealed class GameLog
{
    public const string Note = "Built from what you can see; some steps may be grouped.";
    /// <summary>The page receives the newest lines only (the count of all lines goes with them).</summary>
    public const int Shown = 400;

    public sealed record Part(string? Text = null, string? Card = null, int? Seat = null, bool Possessive = false);
    /// <summary>kind: turn · step · event. Tag: which kind of event (tests and the report; not sent to the page).</summary>
    public sealed record Line(int Turn, string Kind, ImmutableArray<Part> Parts, string Tag = "")
    {
        /// <summary>The line as plain text (tests, the report): seats as "you" / "Seat n", cards by name.</summary>
        public string ToText(Func<string, string> cardName, int you)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var p in Parts)
            {
                if (p.Text != null) sb.Append(p.Text);
                else if (p.Card != null) sb.Append(cardName(p.Card));
                else if (p.Seat is int s)
                    sb.Append(s == you ? (p.Possessive ? "your" : "you") : "Seat " + (s + 1).ToString(CultureInfo.InvariantCulture) + (p.Possessive ? "’s" : ""));
            }
            string t = sb.ToString();
            return t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;
        }
    }

    private readonly List<Line> _lines = new();
    private readonly SortedDictionary<string, CardFactsView> _facts = new(StringComparer.Ordinal);
    private PlayerView? _prev;
    private string? _pendingStep;
    private string? _lastRaw;
    private int _choiceSeq = -1;
    // Cards the seat took from a library by an answer of its own, not yet seen to arrive: they are not draws.
    private readonly List<string> _taken = new();

    public IReadOnlyList<Line> Lines => _lines;
    /// <summary>Card facts of every definition a line names, as the seat could read them when it saw the card.</summary>
    public IReadOnlyDictionary<string, CardFactsView> Facts => _facts;

    /// <summary>Reads the seat's view and adds the lines for what changed since the last one.</summary>
    public void Observe(PlayerSeat seat, bool quietChoices = false)
    {
        var v = seat.View();
        foreach (var d in DefsIn(v))
            if (!_facts.ContainsKey(d) && seat.CardFacts(d) is CardFactsView f) _facts[d] = f;
        var chosen = new List<(string, ImmutableArray<Part>)>();
        foreach (var c in seat.PublicChoices(_choiceSeq))
        {
            _choiceSeq = c.Seq;
            if (!_facts.ContainsKey(c.DefinitionId) && seat.CardFacts(c.DefinitionId) is CardFactsView f) _facts[c.DefinitionId] = f;
            // A mode is already on the line that puts its spell or ability on the stack; the colour of mana made is
            // chosen at nearly every payment and would bury the rest.
            if (c.Kind is not ("mode" or "mana") && !quietChoices) chosen.Add(("chosen", Choice(c, v)));
        }
        if (_prev != null) Add(Diff(_prev, v, ref _pendingStep, chosen, _taken));
        _prev = v;
        _taken.Clear();
    }

    /// <summary>§4zh: a player proposed to repeat something. Public: every player is asked about it.</summary>
    public void LoopStarted(LoopProposedEvent e) => _lines.Add(new Line(_prev?.TurnNumber ?? 0, "event",
        ImmutableArray.Create(P(e.PlayerIndex), T(" proposed to repeat something " + Times(e.Times) + ".")), "loop"));

    public void LoopEnded(LoopEndedEvent e, int times)
    {
        var parts = new List<Part> { T("The repeating ended: done " + Times(e.Rounds) + (e.Rounds < times ? " of " + times : "") + ".") };
        if (e.Rounds < times && !string.IsNullOrEmpty(e.Reason))
        {
            // The engine's words call the players "P0" to "P3".
            var bits = System.Text.RegularExpressions.Regex.Split(" " + e.Reason, @"\bP([0-3])\b");
            for (int i = 0; i < bits.Length; i++)
                if (i % 2 == 1) parts.Add(P(bits[i][0] - '0'));
                else if (bits[i].Length > 0) parts.Add(T(bits[i]));
        }
        _lines.Add(new Line(_prev?.TurnNumber ?? 0, "event", parts.ToImmutableArray(), "loop"));
    }

    private static string Times(int n) => n == 1 ? "once" : n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " times";

    /// <summary>Test only (the ablation of the log's P2 test): a text line, added when it differs from the last one.</summary>
    public void AddRaw(string text)
    {
        if (text == _lastRaw) return;
        _lastRaw = text;
        _lines.Add(new Line(_prev?.TurnNumber ?? 0, "event", ImmutableArray.Create(new Part(Text: text)), "raw"));
    }

    /// <summary>O-21: a search of the seat's own that ended with no card says so. No card is named (701.23b).</summary>
    public void EmptySearch() =>
        _lines.Add(new Line(_prev?.TurnNumber ?? 0, "event", ImmutableArray.Create(new Part(Text: "The search found no matching card.")), "search"));

    /// <summary>
    /// The seat's own answer to a look or a search: which cards it took and where they went. Said from the answer, so
    /// call it once the engine has accepted it and before the next <see cref="Observe"/>.
    /// </summary>
    public void Took(PlayerSeat seat, Taking t)
    {
        foreach (var d in t.Taken.Concat(t.ToGraveyard))
            if (!_facts.ContainsKey(d) && seat.CardFacts(d) is CardFactsView f) _facts[d] = f;
        var parts = new List<Part>();
        void Names(IReadOnlyList<string> defs)
        {
            for (int i = 0; i < defs.Count; i++)
            {
                if (i > 0) parts.Add(T(i == defs.Count - 1 ? " and " : ", "));
                parts.Add(C(defs[i]));
            }
        }
        if (t.Taken.Count > 0)
        {
            parts.Add(P(seat.View().Seat)); parts.Add(T(" took ")); Names(t.Taken); parts.Add(T(" from ")); parts.Add(Ps(t.LibraryOwner));
            parts.Add(T(" library" + (t.To == null ? "." : ", " + t.To + ".")));
        }
        else { parts.Add(P(seat.View().Seat)); parts.Add(T(" took no card.")); }
        if (t.ToGraveyard.Count > 0) { parts.Add(T(" ")); Names(t.ToGraveyard); parts.Add(T(" went to the graveyard.")); }
        if (t.Then != null) parts.Add(T(" " + t.Then));
        _lines.Add(new Line(_prev?.TurnNumber ?? 0, "event", parts.ToImmutableArray(), "took"));
        _taken.AddRange(t.Taken);
    }

    public sealed record Taking(IReadOnlyList<string> Taken, int LibraryOwner, string? To, IReadOnlyList<string> ToGraveyard, string? Then);

    private void Add(IEnumerable<Line> lines) => _lines.AddRange(lines);

    private static IEnumerable<string> DefsIn(PlayerView v)
    {
        foreach (var c in v.Self.Hand) yield return c.DefinitionId;
        foreach (var p in v.Battlefield) yield return p.DefinitionId;
        foreach (var s in v.Stack) yield return s.DefinitionId;
        foreach (var c in v.Exile) yield return c.DefinitionId;
        foreach (var s in v.Seats)
        {
            foreach (var c in s.Graveyard) yield return c.DefinitionId;
            foreach (var c in s.CommandZone) yield return c.DefinitionId;
            foreach (var d in s.CommanderDamageTaken) yield return d.DefinitionId;
        }
    }

    // ------------------------------------------------------------------ the diff

    private static Part T(string text) => new(Text: text);
    private static Part C(string def) => new(Card: def);
    private static Part P(int seat) => new(Seat: seat);
    private static Part Ps(int seat) => new(Seat: seat, Possessive: true);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Cards(int n) => n == 1 ? "a card" : N(n) + " cards";

    public static readonly IReadOnlyDictionary<TurnStep, string> StepNames = new Dictionary<TurnStep, string>
    {
        [TurnStep.Untap] = "untap step", [TurnStep.Upkeep] = "upkeep", [TurnStep.Draw] = "draw step",
        [TurnStep.Main1] = "first main phase", [TurnStep.BeginningOfCombat] = "beginning of combat",
        [TurnStep.DeclareAttackers] = "declare attackers", [TurnStep.DeclareBlockers] = "declare blockers",
        [TurnStep.FirstStrikeDamage] = "first-strike damage", [TurnStep.CombatDamage] = "combat damage",
        [TurnStep.EndOfCombat] = "end of combat", [TurnStep.Main2] = "second main phase", [TurnStep.End] = "end step",
        [TurnStep.Cleanup] = "cleanup",
    };

    /// <summary>
    /// The lines for what changed from <paramref name="a"/> to <paramref name="b"/>, both views of the same seat.
    /// <paramref name="pendingStep"/> carries a step's name until something happens in it (quiet steps get no line).
    /// </summary>
    public static List<Line> Diff(PlayerView a, PlayerView b, ref string? pendingStep,
        IReadOnlyList<(string Tag, ImmutableArray<Part> Parts)>? chosen = null, IReadOnlyList<string>? taken = null)
    {
        var mine = taken?.ToList() ?? new List<string>();
        var events = new List<(string Tag, ImmutableArray<Part> Parts)>();
        void E(string tag, ImmutableArray<Part> parts) => events.Add((tag, parts));
        var outLines = new List<Line>();
        int me = b.Seat;
        if (b.Status.IsPreGame) return outLines;

        bool newTurn = a.Status.IsPreGame || a.TurnNumber != b.TurnNumber || a.ActivePlayer != b.ActivePlayer;
        if (newTurn)
        {
            outLines.Add(new Line(b.TurnNumber, "turn", ImmutableArray.Create(T("Turn " + N(b.TurnNumber) + ": "), Ps(b.ActivePlayer), T(" turn")), "turn"));
            pendingStep = StepNames.GetValueOrDefault(b.Step, b.Step.ToString());
        }
        else if (a.Step != b.Step) pendingStep = StepNames.GetValueOrDefault(b.Step, b.Step.ToString());

        // Cards that appeared in a public zone this step (new object ids), to say where a card went.
        var newGrave = new List<(int Seat, CardView Card)>();
        var oldGrave = new HashSet<int>(a.Seats.SelectMany(s => s.Graveyard.Select(c => c.ObjectId)));
        var newGraveIds = new HashSet<int>(b.Seats.SelectMany(s => s.Graveyard.Select(c => c.ObjectId)));
        foreach (var s in b.Seats) foreach (var c in s.Graveyard) if (!oldGrave.Contains(c.ObjectId)) newGrave.Add((s.Seat, c));
        var oldExile = new HashSet<int>(a.Exile.Select(c => c.ObjectId));
        var newExile = b.Exile.Where(c => !oldExile.Contains(c.ObjectId)).ToList();
        var oldCmd = new HashSet<int>(a.Seats.SelectMany(s => s.CommandZone.Select(c => c.ObjectId)));
        var newCmd = new List<(int Seat, CardView Card)>();
        foreach (var s in b.Seats) foreach (var c in s.CommandZone) if (!oldCmd.Contains(c.ObjectId)) newCmd.Add((s.Seat, c));
        var oldBf = a.Battlefield.ToDictionary(p => p.ObjectId);
        var newBf = b.Battlefield.ToDictionary(p => p.ObjectId);
        var entered = b.Battlefield.Where(p => !oldBf.ContainsKey(p.ObjectId)).ToList();

        T? Take<T>(List<T> list, Func<T, bool> match) where T : class
        {
            int k = list.FindIndex(x => match(x));
            if (k < 0) return null;
            var x = list[k]; list.RemoveAt(k); return x;
        }
        (int Seat, CardView Card)? TakeSeat(List<(int Seat, CardView Card)> list, string def)
        {
            int k = list.FindIndex(x => x.Card.DefinitionId == def);
            if (k < 0) return null;
            var x = list[k]; list.RemoveAt(k); return x;
        }
        string DefOf(TargetType type, int id)
        {
            if (type == TargetType.StackItem)
                return (b.Stack.FirstOrDefault(s => s.StackId == id) ?? a.Stack.FirstOrDefault(s => s.StackId == id))?.DefinitionId ?? "";
            return newBf.TryGetValue(id, out var p) ? p.DefinitionId : oldBf.TryGetValue(id, out var q) ? q.DefinitionId : "";
        }

        // The stack: items put on it, then items that left it.
        var oldStack = a.Stack.Select(s => s.StackId).ToHashSet();
        var newStack = b.Stack.Select(s => s.StackId).ToHashSet();
        foreach (var s in b.Stack.Where(s => !oldStack.Contains(s.StackId)))
        {
            var parts = new List<Part>();
            switch (s.Kind)
            {
                case StackItemKind.Spell when s.IsCopy: parts.AddRange(new[] { T("A copy of "), C(s.DefinitionId), T(" was put on the stack") }); break;
                case StackItemKind.Spell: parts.AddRange(new[] { P(s.Controller), T(" cast "), C(s.DefinitionId) }); if (s.AsAdventure) parts.Add(T(" as an Adventure")); break;
                case StackItemKind.TriggeredAbility: parts.AddRange(new[] { C(s.DefinitionId), T(" triggered") }); break;
                default: parts.AddRange(new[] { P(s.Controller), T(" activated "), C(s.DefinitionId) }); break;
            }
            // Modes and X are public (700.2, 601.2b): the engine's description says the modes (and X) of a spell, the
            // sentence of an ability; X is added where the description doesn't say it.
            string said = (s.Description ?? "").Replace("\n", " ");
            if (s.X is int x && !said.Contains("X = ", StringComparison.Ordinal)) parts.Add(T(" with X = " + N(x)));
            if (said.Length > 0) parts.Add(T(": " + (s.Targets.IsDefaultOrEmpty ? said : said.TrimEnd('.'))));
            if (!s.Targets.IsDefault && s.Targets.Length > 0)
            {
                parts.Add(T(", targeting "));
                for (int i = 0; i < s.Targets.Length; i++)
                {
                    if (i > 0) parts.Add(T(i == s.Targets.Length - 1 ? " and " : ", "));
                    var t = s.Targets[i];
                    if (t.Type == TargetType.Player) parts.Add(P(t.Id));
                    else { string d = DefOf(t.Type, t.Id); parts.Add(d.Length > 0 ? C(d) : T("a card")); }
                }
            }
            E("stack-put", parts.ToImmutableArray());
        }
        var resolvedPermanents = new HashSet<int>();
        foreach (var s in a.Stack.Where(s => !newStack.Contains(s.StackId)))
        {
            if (s.Kind != StackItemKind.Spell)
            {
                E("stack-leave", ImmutableArray.Create(T("The ability of "), C(s.DefinitionId), T(" left the stack")));
                continue;
            }
            var perm = entered.FirstOrDefault(p => p.DefinitionId == s.DefinitionId && !resolvedPermanents.Contains(p.ObjectId) && !p.IsToken);
            if (perm != null && !s.IsCopy)
            {
                resolvedPermanents.Add(perm.ObjectId);
                E("resolve-enter", ImmutableArray.Create(C(s.DefinitionId), T(" resolved and entered the battlefield under "), Ps(perm.Controller), T(" control")));
                continue;
            }
            var g = s.IsCopy ? null : TakeSeat(newGrave, s.DefinitionId);
            if (g is { } gy) E("stack-leave", ImmutableArray.Create(C(s.DefinitionId), T(" left the stack, to "), Ps(gy.Seat), T(" graveyard")));
            else if (!s.IsCopy && Take(newExile, c => c.DefinitionId == s.DefinitionId) != null)
                E("stack-leave", ImmutableArray.Create(C(s.DefinitionId), T(" left the stack, to exile")));
            else E("stack-leave", ImmutableArray.Create(C(s.DefinitionId), T(" left the stack")));
        }

        // The battlefield: what left (and to which public zone), then what entered.
        foreach (var p in a.Battlefield.Where(p => !newBf.ContainsKey(p.ObjectId)))
        {
            var name = p.IsToken ? new[] { T("A "), C(p.DefinitionId), T(" token") } : new[] { C(p.DefinitionId) };
            if (!p.IsToken && TakeSeat(newGrave, p.DefinitionId) is { } gy)
                E("bf-to-graveyard", name.Concat(new[] { T(" went to "), Ps(gy.Seat), T(" graveyard") }).ToImmutableArray());
            else if (!p.IsToken && Take(newExile, c => c.DefinitionId == p.DefinitionId) != null)
                E("bf-to-exile", name.Concat(new[] { T(" was exiled") }).ToImmutableArray());
            else if (!p.IsToken && TakeSeat(newCmd, p.DefinitionId) is { } cz)
                E("bf-to-command", name.Concat(new[] { T(" went to the command zone") }).ToImmutableArray());
            else E("bf-leave", name.Concat(new[] { T(" left the battlefield") }).ToImmutableArray());
        }
        foreach (var p in entered.Where(p => !resolvedPermanents.Contains(p.ObjectId)))
        {
            var name = p.IsToken ? new[] { T("A "), C(p.DefinitionId), T(" token") } : new[] { C(p.DefinitionId) };
            E("bf-enter", name.Concat(new[] { T(" entered the battlefield under "), Ps(p.Controller), T(" control") }).ToImmutableArray());
        }

        // The choice made as a permanent entered (614.12a), public on the view.

        // Public zones: what else arrived, and what left a graveyard or exile without a line above.
        foreach (var (seat, c) in newGrave) E("graveyard-add", ImmutableArray.Create(C(c.DefinitionId), T(" was put into "), Ps(seat), T(" graveyard")));
        foreach (var c in newExile) E("exile-add", ImmutableArray.Create(C(c.DefinitionId), T(" was exiled")));
        foreach (var (seat, c) in newCmd) E("command-add", ImmutableArray.Create(C(c.DefinitionId), T(" went to the command zone")));
        foreach (var s in a.Seats)
            foreach (var c in s.Graveyard.Where(c => !newGraveIds.Contains(c.ObjectId)))
                E("graveyard-leave", ImmutableArray.Create(C(c.DefinitionId), T(" left "), Ps(s.Seat), T(" graveyard")));
        var exileNow = b.Exile.Select(c => c.ObjectId).ToHashSet();
        foreach (var c in a.Exile.Where(c => !exileNow.Contains(c.ObjectId)))
            E("exile-leave", ImmutableArray.Create(C(c.DefinitionId), T(" left exile")));

        // Hands: your own new cards by name; another seat's by count only (P2), drawn when its library shrank as much.
        foreach (var sb in b.Seats)
        {
            var sa = a.Seats.FirstOrDefault(x => x.Seat == sb.Seat);
            if (sa == null) continue;
            int libDrop = Math.Max(0, sa.LibrarySize - sb.LibrarySize);
            if (sb.Seat == me)
            {
                var had = a.Self.Hand.Select(c => c.ObjectId).ToHashSet();
                foreach (var c in b.Self.Hand.Where(c => !had.Contains(c.ObjectId)))
                {
                    if (mine.Remove(c.DefinitionId)) { libDrop = Math.Max(0, libDrop - 1); continue; }   // Took said it
                    if (libDrop > 0) { libDrop--; E("draw-own", ImmutableArray.Create(P(me), T(" drew "), C(c.DefinitionId))); }
                    else E("hand-add-own", ImmutableArray.Create(C(c.DefinitionId), T(" was put into "), Ps(me), T(" hand")));
                }
                continue;
            }
            int gain = sb.HandSize - sa.HandSize;
            if (gain <= 0) continue;
            int drew = Math.Min(gain, libDrop);
            if (drew > 0) E("draw", ImmutableArray.Create(P(sb.Seat), T(" drew " + Cards(drew))));
            if (gain > drew) E("hand-add", ImmutableArray.Create(P(sb.Seat), T(" put " + Cards(gain - drew) + " into their hand")));
        }

        // Combat: attackers by the player they attack, blockers by what they block.
        var attacks = b.Battlefield.Where(p => p.AttackingPlayer != null
            && !(oldBf.TryGetValue(p.ObjectId, out var q) && q.AttackingPlayer == p.AttackingPlayer)).ToList();
        foreach (var grp in attacks.GroupBy(p => p.Controller))
        {
            var parts = new List<Part> { P(grp.Key), T(" attacked with ") };
            int i = 0;
            foreach (var p in grp)
            {
                if (i++ > 0) parts.Add(T(", "));
                parts.Add(C(p.DefinitionId)); parts.Add(T(" → ")); parts.Add(P(p.AttackingPlayer!.Value));
            }
            E("attack", parts.ToImmutableArray());
        }
        foreach (var p in b.Battlefield)
        {
            var before = oldBf.TryGetValue(p.ObjectId, out var q) && !q.BlockingAttackers.IsDefault ? q.BlockingAttackers.ToHashSet() : new HashSet<int>();
            var added = p.BlockingAttackers.IsDefault ? new List<int>() : p.BlockingAttackers.Where(x => !before.Contains(x)).ToList();
            if (added.Count == 0) continue;
            var parts = new List<Part> { C(p.DefinitionId), T(" blocks ") };
            for (int i = 0; i < added.Count; i++)
            {
                if (i > 0) parts.Add(T(i == added.Count - 1 ? " and " : ", "));
                string d = DefOf(TargetType.Permanent, added[i]);
                parts.Add(d.Length > 0 ? C(d) : T("an attacker"));
            }
            E("block", parts.ToImmutableArray());
        }

        // Life, poison, commander damage, and players leaving the game.
        foreach (var sb in b.Seats)
        {
            var sa = a.Seats.FirstOrDefault(x => x.Seat == sb.Seat);
            if (sa == null) continue;
            if (sb.Life != sa.Life)
            {
                int d = sb.Life - sa.Life;
                E("life", ImmutableArray.Create(P(sb.Seat), T((d < 0 ? " lost " + N(-d) : " gained " + N(d)) + " life (" + N(sa.Life) + " → " + N(sb.Life) + ")")));
            }
            if (sb.PoisonCounters != sa.PoisonCounters)
                E("poison", ImmutableArray.Create(T("Poison counters on "), P(sb.Seat), T(": " + N(sb.PoisonCounters))));
            foreach (var d in sb.CommanderDamageTaken)
            {
                int before = sa.CommanderDamageTaken.FirstOrDefault(x => x.CommanderKey == d.CommanderKey)?.Amount ?? 0;
                if (d.Amount > before)
                    E("commander-damage", ImmutableArray.Create(C(d.DefinitionId), T(" dealt " + N(d.Amount - before) + " commander damage to "), P(sb.Seat), T(" (total " + N(d.Amount) + ")")));
            }
            if (sb.HasLeft && !sa.HasLeft) E("left", ImmutableArray.Create(P(sb.Seat), T(" left the game")));
            else if (sb.HasLost && !sa.HasLost) E("lost", ImmutableArray.Create(P(sb.Seat), T(" lost the game")));
        }
        // What was chosen in public since the last look (PlayerApi 1.37.0).
        if (chosen != null) events.AddRange(chosen);
        if (b.Status.IsGameOver && !a.Status.IsGameOver)
            E("game-over", b.Status.Winner is int w ? ImmutableArray.Create(T("The game is over: "), P(w), T(" won")) : ImmutableArray.Create(T("The game is over: a draw")));

        if (events.Count > 0 && pendingStep != null)
        {
            outLines.Add(new Line(b.TurnNumber, "step", ImmutableArray.Create(T(pendingStep)), "step"));
            pendingStep = null;
        }
        foreach (var (tag, e) in events) outLines.Add(new Line(b.TurnNumber, "event", e, tag));
        return outLines;
    }

    private static ImmutableArray<Part> Choice(PublicChoice c, PlayerView v)
    {
        var card = C(c.DefinitionId);
        if (c.Kind == "player" && v.Seats.FirstOrDefault(s => s.Name == c.Chosen) is { } other)
            return ImmutableArray.Create(P(c.Player), T(" chose "), P(other.Seat), T(" for "), card);
        string what = c.Kind == "color" ? ColorWords.GetValueOrDefault(c.Chosen, c.Chosen) : c.Chosen;
        return c.Kind switch
        {
            "dice" => ImmutableArray.Create(P(c.Player), T(" rolled " + what + " for "), card),
            _ => ImmutableArray.Create(P(c.Player), T(" chose " + what + " for "), card),
        };
    }

    private static readonly IReadOnlyDictionary<string, string> ColorWords = new Dictionary<string, string>
    {
        ["W"] = "white", ["U"] = "blue", ["B"] = "black", ["R"] = "red", ["G"] = "green",
    };

    // ------------------------------------------------------------------ JSON for the page

    /// <summary>Writes the log as the value of the property "log" of the object <paramref name="w"/> is in.</summary>
    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject("log");
        w.WriteString("note", Note);
        w.WriteNumber("total", _lines.Count);
        var shown = _lines.Skip(Math.Max(0, _lines.Count - Shown)).ToList();
        var defs = new SortedSet<string>(StringComparer.Ordinal);
        w.WriteStartArray("lines");
        foreach (var l in shown)
        {
            w.WriteStartObject();
            w.WriteNumber("turn", l.Turn);
            w.WriteString("kind", l.Kind);
            w.WriteStartArray("parts");
            foreach (var p in l.Parts)
            {
                w.WriteStartObject();
                if (p.Text != null) w.WriteString("t", p.Text);
                else if (p.Card != null) { w.WriteString("card", p.Card); defs.Add(p.Card); }
                else if (p.Seat is int s) { w.WriteNumber("seat", s); if (p.Possessive) w.WriteBoolean("poss", true); }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartObject("cards");
        foreach (var d in defs)
            if (_facts.TryGetValue(d, out var f)) { w.WritePropertyName(d); HumanSeatView.WriteFacts(w, f); }
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
