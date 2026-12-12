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
        WritePool(w, "manaPool", v.Self.ManaPool);
        WriteCards(w, "hand", v.Self.Hand, defs);
        w.WriteEndObject();

        // Which seat owns each commander key: from the seats' own command-zone cast lists and the battlefield.
        var keyOwner = new SortedDictionary<int, int>();
        foreach (var s in v.Seats)
            foreach (var c in s.CommanderCasts) keyOwner.TryAdd(c.CommanderKey, s.Seat);
        foreach (var p in v.Battlefield)
            if (p.CommanderKey is int k) keyOwner.TryAdd(k, p.Owner);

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
        foreach (var p in v.Battlefield)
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
            if (p.AttachedToObjectId is int at) { w.WriteStartObject("attachedTo"); w.WriteNumber("oid", at); w.WriteEndObject(); }
            else w.WriteNull("attachedTo");
            w.WriteStartArray("attachedHere");
            foreach (var a in p.AttachedHere) { w.WriteStartObject(); w.WriteNumber("oid", a); w.WriteEndObject(); }
            w.WriteEndArray();
            WriteStrings(w, "types", p.Types);
            WriteStrings(w, "subtypes", p.Subtypes);
            WriteStrings(w, "colors", p.Colors);
            if (p.Power is int pw) w.WriteNumber("power", pw); else w.WriteNull("power");
            if (p.Toughness is int tg) w.WriteNumber("toughness", tg); else w.WriteNull("toughness");
            WriteStrings(w, "keywords", p.Keywords);
            if (p.WardCost is ManaCost wc) w.WriteString("ward", CostText(wc)); else w.WriteNull("ward");
            w.WriteBoolean("isCommander", p.CommanderKey != null);
            if (p.AttackingPlayer is int ap) w.WriteNumber("attacking", ap); else w.WriteNull("attacking");
            w.WriteStartArray("blocking");
            foreach (var b in p.BlockingAttackers) { w.WriteStartObject(); w.WriteNumber("oid", b); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteEndObject();
        }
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
            w.WriteEndObject();
        }
        w.WriteEndArray();

        WriteCards(w, "exile", v.Exile, defs);

        // The prompt before the card facts: it names definitions too.
        w.WritePropertyName("prompt");
        if (req == null) w.WriteNullValue();
        else Prompts.Write(w, req, v, defs);

        w.WriteStartObject("cards");
        foreach (var d in defs)
        {
            var f = seat.CardFacts(d);
            if (f == null) continue;
            w.WritePropertyName(d);
            WriteFacts(w, f);
        }
        w.WriteEndObject();
    }

    /// <summary>One definition's card facts, as an object value (the page's card text).</summary>
    internal static void WriteFacts(Utf8JsonWriter w, CardFactsView f)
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
        w.WriteEndObject();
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

    internal static void WritePool(Utf8JsonWriter w, string name, ManaPool p)
    {
        w.WriteStartObject(name);
        w.WriteNumber("W", p.White);
        w.WriteNumber("U", p.Blue);
        w.WriteNumber("B", p.Black);
        w.WriteNumber("R", p.Red);
        w.WriteNumber("G", p.Green);
        w.WriteNumber("C", p.Colorless);
        w.WriteEndObject();
    }

    /// <summary>A mana cost in the usual braces: {2}{W}{W}. Display only.</summary>
    internal static string CostText(ManaCost c)
    {
        var sb = new System.Text.StringBuilder();
        if (c.Generic > 0 || c.Total == 0) sb.Append('{').Append(c.Generic.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('}');
        for (int i = 0; i < c.White; i++) sb.Append("{W}");
        for (int i = 0; i < c.Blue; i++) sb.Append("{U}");
        for (int i = 0; i < c.Black; i++) sb.Append("{B}");
        for (int i = 0; i < c.Red; i++) sb.Append("{R}");
        for (int i = 0; i < c.Green; i++) sb.Append("{G}");
        for (int i = 0; i < c.Colorless; i++) sb.Append("{C}");
        return sb.ToString();
    }
}
