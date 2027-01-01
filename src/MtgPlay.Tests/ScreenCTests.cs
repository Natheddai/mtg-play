using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Screen C (ruling PLAY-2027-01-01-screen-c-lands-and-mana): mana on the screen and what Skip stops at. The
/// page's own part (land piles, the mana displays, "In effect now") is checked in tools/verify/screen.mjs.</summary>
public static partial class Program
{
    private static void ScreenCTests()
    {
        Test("type picker: each deck's commonest creature type leads the ranking", DeckTypeCounts);
        Test("land look: a printed land says what it makes", LandMakes);
        Test("screen C: Skip stops for what would hit all your creatures or permanents, not others', nor a plain spell", SkipHitsAll);
        Test("screen C: the page's JSON carries the view's mana (pools, ready mana with 'at least', each permanent's), and nothing else", ManaJson);
        Test("screen C: in real games every seat's mana in the page's JSON is the view's", ManaJsonLive);
    }

    // The type picker ranks by the decklist: each deck's commonest type leads it.
    private static void DeckTypeCounts()
    {
        foreach (var (deck, top) in new[] { ("dain", "Dwarf"), ("slow_samurai", "Samurai"), ("vrondiss", "Dragon") })
        {
            using var ui = new Ui(UiOpts());
            ui.Post("/api/new", new { deck, seed = 0 });
            var own = ui.Server.OwnDeck;
            var counts = HumanSeatView.CreatureTypeCounts(ui.Server.Game!.SeatHandle(0), own);
            var ranked = counts.OrderByDescending(c => c.Value).ToList();
            Eq(ranked[0].Key, top, deck + ": the commonest type");
            Assert(ranked[0].Value > ranked[1].Value && !counts.ContainsKey("every creature type"), deck + ": alone at the top, changelings not counted as every type");
        }
    }

    // Off the battlefield a land is coloured by its printed card.
    private static void LandMakes()
    {
        static string Makes(string types, string subtypes, string text) => string.Join("", HumanSeatView.LandMana(new CardFactsView("x", "X", null, 0,
            types.Split(' ').ToImmutableArray(), subtypes.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToImmutableArray(),
            ImmutableArray<string>.Empty, null, null, ImmutableArray<string>.Empty, null, text)) ?? new[] { "-" });
        Eq(Makes("Land", "Forest", ""), "G", "a basic type");
        Eq(Makes("Land", "Mountain Forest", "X enters tapped."), "RG", "two basic types");
        Eq(Makes("Land", "", "{T}: Add {W} or {U}."), "WU", "an Add line");
        Eq(Makes("Land", "", "{R/W}, {T}: Add {R}{R}, {R}{W}, or {W}{W}."), "WR", "only what follows Add");
        Eq(Makes("Land", "", "{T}: Add {C}.\n{T}: Add one mana of any color."), "WUBRGC", "any color");
        Eq(Makes("Land", "", "{T}: Add one mana of any color in your commander's color identity."), "identity", "the commander's colors");
        Eq(Makes("Land", "", "{T}, Sacrifice X: Search your library for a basic land card."), "", "no mana");
        Eq(Makes("Artifact", "", "{T}: Add {W}."), "-", "not a land");
    }

    private static void SkipHitsAll()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var v = ui.Server.Game!.SeatHandle(0).View();
        var pass = new PriorityActionRequest(1, 0, TurnStep.Main1, true,
            ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0)));
        StackItemView Item(int id, int controller, int[]? creatures = null, int[]? permanents = null) =>
            new(id, StackItemKind.Spell, "plains", controller, null, ImmutableArray<Target>.Empty, false, false, null)
            {
                HitsAllCreaturesOf = creatures?.ToImmutableArray(),
                HitsAllPermanentsOf = permanents?.ToImmutableArray(),
            };
        string Stops(params StackItemView[] stack) => string.Join("; ", Prompts.SkipStops(pass, v with { Stack = stack.ToImmutableArray() })
            .Select(s => s.StackId + " " + s.Why));
        const string Creatures = "something on the stack would hit all your creatures", Permanents = "something on the stack would hit all your permanents";

        Eq(Stops(Item(700, 1, creatures: new[] { 0, 2, 3 })), "700 " + Creatures, "a board wipe that hits you");
        Eq(Stops(Item(700, 1, permanents: new[] { 0 })), "700 " + Permanents, "all your permanents");
        Eq(Stops(Item(700, 1, creatures: new[] { 1, 2, 3 }, permanents: new[] { 2 })), "", "a wipe that hits only others");
        Eq(Stops(Item(700, 1)), "", "an ordinary creature spell");
        Eq(Stops(Item(700, 1, creatures: new[] { 0 }), Item(701, 2), Item(702, 3, permanents: new[] { 0 })),
            "700 " + Creatures + "; 702 " + Permanents, "each item is listed, so the page can stop once for each");
    }

    private static void ManaJson()
    {
        var land = new PermanentView(500, "plains", 0, 0, false, false, 0, false, 0, null, null,
            ImmutableArray<int>.Empty, ImmutableArray.Create("Land"), ImmutableArray<string>.Empty, ImmutableArray<string>.Empty,
            null, null, ImmutableArray<string>.Empty, null, null, null, ImmutableArray<int>.Empty)
        { Mana = new PermanentManaView(ImmutableArray.Create(ManaColor.White, ManaColor.Blue), true) };
        JsonElement Json(Action<Utf8JsonWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
            return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
        }
        var defs = new SortedSet<string>(StringComparer.Ordinal);
        JsonElement Permanent(PermanentView p)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) HumanSeatView.WritePermanent(w, p, defs);
            return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
        }
        Eq(Permanent(land).GetProperty("mana").GetRawText(), "{\"colors\":[\"W\",\"U\"],\"usable\":true}", "a permanent's mana");
        Assert(!Permanent(land with { Mana = null }).TryGetProperty("mana", out _), "none is written for a permanent without a mana ability");
        var more = Json(w => HumanSeatView.WriteMoreMana(w, new MoreManaView(9, 3, 0, 0, 0, 0, 7) { AtLeast = true })).GetProperty("moreMana");
        Eq(more.GetRawText(), "{\"total\":9,\"W\":3,\"U\":0,\"B\":0,\"R\":0,\"G\":0,\"C\":7,\"atLeast\":true,\"colorsAtLeast\":false}", "ready mana");
        var pool = new ManaPool(1, 0, 0, 0, 0, 0, ImmutableArray.Create(new ManaPile(ManaColor.Green, 2, "forest", 0, false) { Kept = true }));
        var piles = Json(w => HumanSeatView.WritePool(w, "manaPool", pool, defs)).GetProperty("manaPool").GetProperty("piles");
        Assert(piles[0].GetProperty("kept").GetBoolean() && !piles[0].GetProperty("restricted").GetBoolean(), "kept mana is marked");
    }

    /// <summary>A random agent that compares, at every decision, the page's JSON for its seat with the seat's view.</summary>
    private sealed class ManaProbe : IAgent
    {
        private readonly Random2Agent _inner = new();
        public int Pools, Ready, Permanents;
        public string? Wrong;
        public string Name => Random2Agent.AgentName;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c)
        {
            if (r is PriorityActionRequest)
            {
                var v = c.Me.View();
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); HumanSeatView.Write(w, c.Me); w.WriteEndObject(); }
                using var doc = JsonDocument.Parse(ms.ToArray());
                var seats = doc.RootElement.GetProperty("seats").EnumerateArray().ToList();
                for (int i = 0; i < v.Seats.Length; i++)
                {
                    var (s, j) = (v.Seats[i], seats[i]);
                    bool pool = j.TryGetProperty("manaPool", out var p), ready = j.TryGetProperty("moreMana", out var m);
                    if (pool != (s.ManaPool != null) || ready != (s.MoreMana != null)) Wrong = "a seat's mana is there when the view's is not, or the other way";
                    if (pool) { Pools++; if (p.GetProperty("W").GetInt32() != s.ManaPool!.White || p.GetProperty("G").GetInt32() != s.ManaPool.Green) Wrong = "pool numbers"; }
                    if (ready) { Ready++; if (m.GetProperty("total").GetInt32() != s.MoreMana!.Total || m.GetProperty("atLeast").GetBoolean() != s.MoreMana.AtLeast) Wrong = "ready mana"; }
                }
                var written = doc.RootElement.GetProperty("battlefield").EnumerateArray().ToList();
                foreach (var q in written)
                {
                    var p = v.Battlefield.Single(x => x.ObjectId == q.GetProperty("oid").GetInt32());
                    if (q.TryGetProperty("mana", out var mana) != (p.Mana != null)) Wrong = "a permanent's mana";
                    else if (p.Mana != null) { Permanents++; if (mana.GetProperty("colors").GetArrayLength() != p.Mana.Colors.Length) Wrong = "a permanent's colours"; }
                }
            }
            return _inner.Decide(r, c);
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    private static void ManaJsonLive()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var probes = Enumerable.Range(0, 4).Select(_ => new ManaProbe()).ToArray();
        var g = Runner.PlayGame(setup, probes.Cast<IAgent>().ToArray(), 2000UL, new RunOptions(), keepLog: false);
        Assert(g.AgentError == null, g.AgentError ?? "");
        Assert(probes.All(p => p.Wrong == null), string.Join("; ", probes.Select(p => p.Wrong)));
        int ready = probes.Sum(p => p.Ready), permanents = probes.Sum(p => p.Permanents);
        Console.WriteLine($"  seats with floating mana {probes.Sum(p => p.Pools)}, with ready mana {ready}, permanents with mana {permanents}");
        Assert(ready > 0 && permanents > 0, "the game reaches mana");
    }
}
