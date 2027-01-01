using System.Text.RegularExpressions;
using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// P2 through HTTP (ruling PLAY-2026-12-05-ui-slice1 §2): the one place that turns what the human seat may know into
/// the page's JSON. It takes the seat's <see cref="PlayerSeat"/> and nothing else: its View(), its Pending() request
/// and the CardFacts of each definition the view or the request names. No rules logic: it lists what the engine
/// gives, in the engine's order, and computes no legality, cost or combat result.
///
/// Object ids are always written under the key "oid" (stack items under "sid"), so the non-interference test can
/// check every id the page receives.
/// </summary>
public static class HumanSeatView
{
    /// <summary>Writes the seat's view and its prompt as the properties of the object <paramref name="w"/> is in.</summary>
    public static void Write(Utf8JsonWriter w, PlayerSeat seat)
    {
        var v = seat.View();
        var req = seat.Pending();
        var defs = new SortedSet<string>(StringComparer.Ordinal);

        w.WriteNumber("turn", v.TurnNumber);
        w.WriteNumber("activePlayer", v.ActivePlayer);
        w.WriteString("step", v.Step.ToString());
        w.WriteNumber("priorityPlayer", v.PriorityPlayer);
        w.WriteStartObject("status");
        w.WriteBoolean("isPreGame", v.Status.IsPreGame);
        w.WriteBoolean("isGameOver", v.Status.IsGameOver);
        if (v.Status.Winner is int win) w.WriteNumber("winner", win); else w.WriteNull("winner");
        w.WriteString("endReason", v.Status.EndReason);
        w.WriteEndObject();

        w.WriteStartObject("you");
        w.WriteNumber("seat", v.Seat);
        w.WriteNumber("librarySize", v.Self.LibrarySize);
        w.WriteNumber("mulligansTaken", v.Self.MulligansTaken);
        w.WriteBoolean("hasKeptHand", v.Self.HasKeptHand);
        WritePool(w, "manaPool", v.Self.ManaPool, defs);
        WriteCards(w, "hand", v.Self.Hand, defs);
        // 401.5 (PlayerApi 1.31.0): the top card of your library while an effect lets you look at it.
        if (v.Self.LibraryTop is { } top) WriteCards(w, "libraryTop", ImmutableArray.Create(top), defs);
        w.WriteEndObject();

        // Which seat owns each commander key: from the seats' own command-zone cast lists and the battlefield.
        var keyOwner = new SortedDictionary<int, int>();
        foreach (var s in v.Seats)
            foreach (var c in s.CommanderCasts) keyOwner.TryAdd(c.CommanderKey, s.Seat);
        foreach (var p in v.Battlefield)
            if (p.CommanderKey is int k) keyOwner.TryAdd(k, p.Owner);

        if (v.Monarch is int monarch) w.WriteNumber("monarch", monarch);
        w.WriteStartArray("seats");
        foreach (var s in v.Seats)
        {
            w.WriteStartObject();
            w.WriteNumber("seat", s.Seat);
            w.WriteString("name", s.Name);
            w.WriteNumber("life", s.Life);
            w.WriteNumber("handSize", s.HandSize);
            w.WriteNumber("librarySize", s.LibrarySize);
            w.WriteBoolean("hasLost", s.HasLost);
            w.WriteBoolean("hasLeft", s.HasLeft);
            w.WriteNumber("poison", s.PoisonCounters);
            // PlayerApi 1.35.0: what attacking this player costs for each creature, and whose next turn ends it.
            if (s.AttackTaxes is { IsDefaultOrEmpty: false } taxes)
            {
                w.WriteStartArray("attackTaxes");
                foreach (var t in taxes)
                {
                    w.WriteStartObject();
                    w.WriteString("cost", CostText(t.Cost));
                    w.WriteNumber("untilTurnOf", t.UntilTurnOf);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            // PlayerApi 1.38.0 (§4zg): the seat's floating mana and the most its permanents could still make; left out when none.
            if (s.ManaPool is { } floating) WritePool(w, "manaPool", floating, defs);
            if (s.MoreMana is { } more) WriteMoreMana(w, more);
            WriteCards(w, "graveyard", s.Graveyard, defs);
            WriteCards(w, "commandZone", s.CommandZone, defs);
            w.WriteStartArray("commanderDamageTaken");
            foreach (var d in s.CommanderDamageTaken)
            {
                defs.Add(d.DefinitionId);
                w.WriteStartObject();
                w.WriteNumber("key", d.CommanderKey);
                w.WriteString("def", d.DefinitionId);
                if (keyOwner.TryGetValue(d.CommanderKey, out int owner)) w.WriteNumber("fromSeat", owner); else w.WriteNull("fromSeat");
                w.WriteNumber("amount", d.Amount);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("commanderCasts");
            foreach (var c in s.CommanderCasts)
            {
                defs.Add(c.DefinitionId);
                w.WriteStartObject();
                w.WriteNumber("key", c.CommanderKey);
                w.WriteString("def", c.DefinitionId);
                w.WriteNumber("casts", c.Casts);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteStartArray("battlefield");
        foreach (var p in v.Battlefield) WritePermanent(w, p, defs);
        w.WriteEndArray();

        w.WriteStartArray("stack");
        foreach (var s in v.Stack)
        {
            defs.Add(s.DefinitionId);
            w.WriteStartObject();
            w.WriteNumber("sid", s.StackId);
            w.WriteString("kind", s.Kind.ToString());
            w.WriteString("def", s.DefinitionId);
            w.WriteNumber("controller", s.Controller);
            if (s.SourceObjectId is int so) { w.WriteStartObject("source"); w.WriteNumber("oid", so); w.WriteEndObject(); }
            else w.WriteNull("source");
            w.WriteStartArray("targets");
            if (!s.Targets.IsDefault)
                foreach (var t in s.Targets) WriteTarget(w, t.Type, t.Id, null);
            w.WriteEndArray();
            w.WriteBoolean("isCopy", s.IsCopy);
            w.WriteBoolean("asAdventure", s.AsAdventure);
            w.WriteString("description", s.Description);
            if (s.X is int x) w.WriteNumber("x", x);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        WriteCards(w, "exile", v.Exile, defs);

        // PlayerApi 1.37.0: why a spell or ability is not offered, and the effects that depend on a chosen word.
        if (v.NoTargets is { IsDefaultOrEmpty: false } blocked)
        {
            w.WriteStartArray("noTargets");
            foreach (var n in blocked)
            {
                defs.Add(n.DefinitionId);
                w.WriteStartObject();
                w.WriteNumber("oid", n.ObjectId);
                w.WriteString("def", n.DefinitionId);
                if (n.AbilityIndex is int ability) w.WriteNumber("ability", ability);
                w.WriteString("reason", n.Reason);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (v.ChosenEffects is { IsDefaultOrEmpty: false } effects)
        {
            w.WriteStartArray("chosenEffects");
            foreach (var e in effects)
            {
                defs.Add(e.DefinitionId);
                w.WriteStartObject();
                w.WriteString("def", e.DefinitionId);
                w.WriteNumber("controller", e.Controller);
                w.WriteString("kind", e.Kind);
                w.WriteString("chosen", e.Chosen);
                w.WriteStartArray("affected");
                foreach (var id in e.Affected) { w.WriteStartObject(); w.WriteNumber("oid", id); w.WriteEndObject(); }
                w.WriteEndArray();
                w.WriteString("until", e.Until);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // The creature type picker's ranking: how many creatures of each type your own decklist has (you know your deck;
        // nothing of another player's is read), and the card that asks, for the heading.
        // The card that asks for a creature type, for the picker's heading (an entry choice names its own).
        if (req is ChooseWordRequest { WordKind: "creatureType", DefinitionId: { } asker }) defs.Add(asker);

        // The prompt before the card facts: it names definitions too.
        w.WritePropertyName("prompt");
        if (req == null) w.WriteNullValue();
        else Prompts.Write(w, req, v, defs, d => SeatFacts.Of(seat, d)?.Name, SeatFacts.For(seat));

        w.WriteStartObject("cards");
        foreach (var d in defs)
        {
            if (d.Length == 0) continue;   // a face-down card this seat may not look at (406.3): no facts to ask for
            var f = SeatFacts.Of(seat, d);
            if (f == null) continue;
            w.WritePropertyName(d);
            WriteFacts(w, f);
        }
        w.WriteEndObject();
    }

    /// <summary>How many creature cards of each type are in the seat's own decklist.</summary>
    public static IReadOnlyDictionary<string, int> CreatureTypeCounts(PlayerSeat seat, IEnumerable<string> ownDeck)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var d in ownDeck)
        {
            var f = SeatFacts.Of(seat, d);
            if (f == null || f.Types.IsDefault || !f.Types.Contains("Creature") || f.Subtypes.IsDefault) continue;
            // A changeling lists "every creature type" after its printed ones (702.73a): only the printed ones count.
            foreach (var t in f.Subtypes.Where(t => t != "every creature type").Distinct())
                counts[t] = counts.GetValueOrDefault(t) + 1;
        }
        return counts;
    }

    /// <summary>What the type picker ranks by, when the seat is asked for a creature type: its own deck's counts.</summary>
    public static void WriteTypeChoice(Utf8JsonWriter w, PlayerSeat seat, IReadOnlyList<string> ownDeck)
    {
        var req = seat.Pending();
        if (req is not (EntryChoiceRequest { EntryKind: "creatureType" } or ChooseWordRequest { WordKind: "creatureType" })) return;
        w.WriteStartObject("typeChoice");
        w.WriteStartObject("deck");
        foreach (var (type, n) in CreatureTypeCounts(seat, ownDeck)) w.WriteNumber(type, n);
        w.WriteEndObject();
        if (req is ChooseWordRequest { DefinitionId: { } asker }) w.WriteString("def", asker);
        w.WriteEndObject();
    }

    /// <summary>One definition's card facts, as an object value (the page's card text).</summary>
    /// <summary>One permanent on the battlefield, as the page reads it (public facts only).</summary>
    public static void WritePermanent(Utf8JsonWriter w, PermanentView p, SortedSet<string> defs)
    {
        defs.Add(p.DefinitionId);
        w.WriteStartObject();
        w.WriteNumber("oid", p.ObjectId);
        w.WriteString("def", p.DefinitionId);
        w.WriteNumber("owner", p.Owner);
        w.WriteNumber("controller", p.Controller);
        w.WriteBoolean("tapped", p.Tapped);
        w.WriteBoolean("summoningSick", p.SummoningSick);
        w.WriteNumber("damage", p.Damage);
        w.WriteBoolean("isToken", p.IsToken);
        w.WriteNumber("plusOne", p.PlusOneCounters);
        // 1.10.0 (122.1): every other kind of counter.
        w.WriteStartArray("counters");
        if (p.Counters is { IsDefault: false } counters)
            foreach (var c in counters) { w.WriteStartObject(); w.WriteString("name", c.Name); w.WriteNumber("count", c.Count); w.WriteEndObject(); }
        w.WriteEndArray();
        if (p.AttachedToObjectId is int at) { w.WriteStartObject("attachedTo"); w.WriteNumber("oid", at); w.WriteEndObject(); }
        else w.WriteNull("attachedTo");
        w.WriteStartArray("attachedHere");
        foreach (var a in p.AttachedHere) { w.WriteStartObject(); w.WriteNumber("oid", a); w.WriteEndObject(); }
        w.WriteEndArray();
        // PlayerApi 1.36.0: the copy of its prepare spell that waits in exile.
        if (p.Prepared is int copy) { w.WriteStartObject("prepared"); w.WriteNumber("oid", copy); w.WriteEndObject(); }
        WriteStrings(w, "types", p.Types);
        WriteStrings(w, "subtypes", p.Subtypes);
        WriteStrings(w, "colors", p.Colors);
        if (p.Power is int pw) w.WriteNumber("power", pw); else w.WriteNull("power");
        if (p.Toughness is int tg) w.WriteNumber("toughness", tg); else w.WriteNull("toughness");
        WriteStrings(w, "keywords", p.Keywords);
        // PlayerApi 1.38.0 (§4zg): what its mana abilities make; left out without one.
        if (p.Mana is { } mana)
        {
            w.WriteStartObject("mana");
            WriteStrings(w, "colors", mana.Colors.IsDefault ? ImmutableArray<string>.Empty : mana.Colors.Select(Prompts.Letter).ToImmutableArray());
            w.WriteBoolean("usable", mana.Usable);
            w.WriteEndObject();
        }
        // PlayerApi 1.2.0: the type or colour chosen as it entered (614.12a), and a back face up (712.8).
        if (p.Chosen != null) w.WriteString("chosen", p.Chosen); else w.WriteNull("chosen");
        w.WriteBoolean("transformed", p.Transformed);
        if (p.WardCost is ManaCost wc) w.WriteString("ward", CostText(wc)); else w.WriteNull("ward");
        w.WriteBoolean("isCommander", p.CommanderKey != null);
        if (p.AttackingPlayer is int ap) w.WriteNumber("attacking", ap); else w.WriteNull("attacking");
        w.WriteStartArray("blocking");
        foreach (var b in p.BlockingAttackers) { w.WriteStartObject(); w.WriteNumber("oid", b); w.WriteEndObject(); }
        w.WriteEndArray();
        // PlayerApi 1.26.0-1.30.0: each is written only when the engine sets it.
        if (p.Loyalty is int loyalty) w.WriteNumber("loyalty", loyalty);
        if (p.Level is int level) w.WriteNumber("level", level);
        if (p.GoadedBy is { IsDefaultOrEmpty: false } goaders)
        {
            w.WriteStartArray("goadedBy");
            foreach (var s in goaders) w.WriteNumberValue(s);
            w.WriteEndArray();
        }
        if (p.NoCombatDamage) w.WriteBoolean("noCombatDamage", true);
        if (p.AttackingPlaneswalker is int walker) { w.WriteStartObject("attackingPlaneswalker"); w.WriteNumber("oid", walker); w.WriteEndObject(); }
        if (p.Text != null) w.WriteString("text", p.Text);
        w.WriteEndObject();
    }

    public static void WriteFacts(Utf8JsonWriter w, CardFactsView f)
    {
        w.WriteStartObject();
        w.WriteString("name", f.Name);
        w.WriteString("cost", f.ManaCost is ManaCost mc ? CostText(mc) : null);
        w.WriteNumber("manaValue", f.ManaValue);
        WriteStrings(w, "types", f.Types);
        WriteStrings(w, "subtypes", f.Subtypes);
        WriteStrings(w, "colors", f.Colors);
        if (f.Power is int pw) w.WriteNumber("power", pw); else w.WriteNull("power");
        if (f.Toughness is int tg) w.WriteNumber("toughness", tg); else w.WriteNull("toughness");
        WriteStrings(w, "keywords", f.Keywords);
        w.WriteString("adventure", f.AdventureId);
        w.WriteString("text", f.Text);
        if (f.Loyalty is int loyalty) w.WriteNumber("loyalty", loyalty);
        if (LandMana(f) is { } makes) { w.WriteStartArray("makes"); foreach (var m in makes) w.WriteStringValue(m); w.WriteEndArray(); }
        w.WriteEndObject();
    }

    /// <summary>The mana a land card makes, read from its printed facts, for a card that isn't on the battlefield (there the
    /// engine states it). Letters of WUBRGC in that order; "identity" for a land of the commander's colors. Null: not a land.</summary>
    public static IReadOnlyList<string>? LandMana(CardFactsView f)
    {
        if (f.Types.IsDefault || !f.Types.Contains("Land")) return null;
        const string all = "WUBRG";
        var found = new HashSet<char>();
        // 305.6: a basic land type gives its mana ability, printed or not.
        if (!f.Subtypes.IsDefault)
            foreach (var t in f.Subtypes)
                if (t switch { "Plains" => 'W', "Island" => 'U', "Swamp" => 'B', "Mountain" => 'R', "Forest" => 'G', _ => ' ' } is var c && c != ' ')
                    found.Add(c);
        bool identity = false;
        foreach (var line in (f.Text ?? "").Split('\n'))
        {
            var add = Regex.Match(line, @"\b[Aa]dd\b[^.]*");
            if (!add.Success) continue;
            if (add.Value.Contains("color identity")) identity = true;
            else if (Regex.IsMatch(add.Value, @"any (one )?color|any combination|that color")) found.UnionWith(all);
            foreach (System.Text.RegularExpressions.Match m in Regex.Matches(add.Value, @"\{([WUBRGC])\}")) found.Add(m.Groups[1].Value[0]);
        }
        var makes = (all + "C").Where(found.Contains).Select(c => c.ToString()).ToList();
        if (identity) makes.Add("identity");
        return makes;
    }

    internal static void WriteCards(Utf8JsonWriter w, string name, ImmutableArray<CardView> cards, SortedSet<string> defs)
    {
        w.WriteStartArray(name);
        if (!cards.IsDefault)
            foreach (var c in cards)
            {
                defs.Add(c.DefinitionId);
                w.WriteStartObject();
                w.WriteNumber("oid", c.ObjectId);
                w.WriteString("def", c.DefinitionId);
                if (c.FaceDown) w.WriteBoolean("faceDown", true);
                if (c.ExiledWith is int with) { w.WriteStartObject("exiledWith"); w.WriteNumber("oid", with); w.WriteEndObject(); }
                if (c.PreparedBy is int by) { w.WriteStartObject("preparedBy"); w.WriteNumber("oid", by); w.WriteEndObject(); }
                w.WriteEndObject();
            }
        w.WriteEndArray();
    }

    internal static void WriteStrings(Utf8JsonWriter w, string name, ImmutableArray<string> xs)
    {
        w.WriteStartArray(name);
        if (!xs.IsDefault) foreach (var x in xs) w.WriteStringValue(x);
        w.WriteEndArray();
    }

    /// <summary>A target as the page shows it: a player by seat, a permanent by "oid", a stack item by "sid".</summary>
    internal static void WriteTarget(Utf8JsonWriter w, TargetType type, int id, string? label)
    {
        w.WriteStartObject();
        w.WriteString("type", type.ToString());
        switch (type)
        {
            case TargetType.Player: w.WriteNumber("seat", id); break;
            case TargetType.StackItem: w.WriteNumber("sid", id); break;
            default: w.WriteNumber("oid", id); break;
        }
        if (label != null) w.WriteString("label", label);
        w.WriteEndObject();
    }

    public static void WriteMoreMana(Utf8JsonWriter w, MoreManaView m)
    {
        w.WriteStartObject("moreMana");
        w.WriteNumber("total", m.Total);
        w.WriteNumber("W", m.White);
        w.WriteNumber("U", m.Blue);
        w.WriteNumber("B", m.Black);
        w.WriteNumber("R", m.Red);
        w.WriteNumber("G", m.Green);
        w.WriteNumber("C", m.Colorless);
        w.WriteBoolean("atLeast", m.AtLeast);
        w.WriteBoolean("colorsAtLeast", m.ColorsAtLeast);
        w.WriteEndObject();
    }

    public static void WritePool(Utf8JsonWriter w, string name, ManaPool p, SortedSet<string>? defs = null)
    {
        w.WriteStartObject(name);
        w.WriteNumber("W", p.White);
        w.WriteNumber("U", p.Blue);
        w.WriteNumber("B", p.Black);
        w.WriteNumber("R", p.Red);
        w.WriteNumber("G", p.Green);
        w.WriteNumber("C", p.Colorless);
        // PlayerApi 1.2.0: tagged mana (ManaPool.Tagged), each pile with its mana and the definition it came from. A pool
        // that holds only piles is not shown as empty.
        w.WriteStartArray("piles");
        if (!p.Tagged.IsDefaultOrEmpty)
            foreach (var pile in p.Tagged)
            {
                defs?.Add(pile.SourceDefinitionId);
                w.WriteStartObject();
                w.WriteString("mana", string.Concat(Enumerable.Repeat("{" + Prompts.Letter(pile.Color) + "}", pile.Count)));
                w.WriteString("color", Prompts.Letter(pile.Color));
                w.WriteNumber("count", pile.Count);
                w.WriteString("def", pile.SourceDefinitionId);
                w.WriteBoolean("restricted", pile.Restricted);
                w.WriteBoolean("kept", pile.Kept);
                w.WriteEndObject();
            }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>A mana cost in the usual braces: {2}{R/W}{W}{W}. PlayerApi 1.2.0: hybrid symbols are shown, never dropped. Display only.</summary>
    public static string CostText(ManaCost c)
    {
        var sb = new System.Text.StringBuilder();
        var hybrid = string.IsNullOrEmpty(c.Hybrid) ? null : c.HybridSymbols;
        bool any = c.Generic > 0 || c.White + c.Blue + c.Black + c.Red + c.Green + c.Colorless > 0 || (hybrid != null && hybrid.Count > 0);
        if (c.Generic > 0 || !any) sb.Append('{').Append(c.Generic.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('}');
        if (hybrid != null) foreach (var h in hybrid) sb.Append(Prompts.Braced(h.Item1));
        for (int i = 0; i < c.White; i++) sb.Append("{W}");
        for (int i = 0; i < c.Blue; i++) sb.Append("{U}");
        for (int i = 0; i < c.Black; i++) sb.Append("{B}");
        for (int i = 0; i < c.Red; i++) sb.Append("{R}");
        for (int i = 0; i < c.Green; i++) sb.Append("{G}");
        for (int i = 0; i < c.Colorless; i++) sb.Append("{C}");
        return sb.ToString();
    }
}
