using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

static partial class Program
{
    private static void CardPickerTests()
    {
        Test("card picker: Green Sun's Twilight with X of 5 or more takes a creature and a land together onto the battlefield", TwilightBoth);
        Test("card picker: kinds are named from the card's words or the cards' shared type, never guessed", KindNames);
        Test("card picker: Dáin's Company puts the rest on the bottom, on the page and in the log", () => RestSaid("dain",
            new[] { "dain_s_company", "mountain", "plains" }, "dain_s_company", "bottom", "went to the bottom of your library in a random order."));
        Test("card picker: Herald's Horn leaves the rest on top, on the page and in the log", () => RestSaid("slow_samurai",
            new[] { "herald_s_horn", "plains", "devoted_retainer" }, "herald_s_horn", "top", "stayed on top of your library."));
        Test("card picker: where the other cards go is not named when nothing says", RestUnsaid);
    }

    private static void RestSaid(string deck, string[] cycle, string spell, string rest, string logged)
    {
        using var ui = new Ui(UiOpts(transform: s =>
        {
            var decks = s.SeatDecks.ToList();
            decks[0] = WithLibrary(decks[0], Enumerable.Range(0, 99).Select(i => cycle[i % cycle.Length]).ToList());
            return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
        }));
        var prompt = PlayToLook(ui, deck, spell, out _);
        Assert(prompt.GetProperty("rest").GetString() == rest, "the page is told where the rest go: " + prompt.GetRawText());
        var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = Array.Empty<int>() });
        Assert(res.GetProperty("ok").GetBoolean(), "taking nothing is accepted: " + res);
        using var doc = JsonDocument.Parse(ui.State());
        var lines = LogLines(doc.RootElement);
        Assert(lines.Any(l => l.StartsWith("you took no card.", StringComparison.Ordinal) && l.EndsWith(logged, StringComparison.Ordinal)),
            "the log says where they went: " + string.Join(" | ", lines.TakeLast(8)));
    }

    private static void RestUnsaid()
    {
        var look = new LibraryLookRequest(1, 0, 5, 3, ImmutableArray.Create(901, 902, 903, 904), ImmutableArray.Create(901), 1, false,
            "look at the top 4 cards of your library (701.20e)");
        Assert(CardPicker.Rest(look, null) == null, "no source");
        Assert(CardPicker.Rest(look, "Look at the top four cards of your library. Put one of them into your hand.") == null, "no word of the others");
        Assert(CardPicker.Rest(look, "When this enters, look at the top four cards of your library. Put the rest on the bottom of your library in a random order.") == "bottom", "the card's words");
    }

    private static List<string> LogLines(JsonElement state) => state.GetProperty("log").GetProperty("lines").EnumerateArray()
        .Select(l => string.Concat(l.GetProperty("parts").EnumerateArray().Select(x => x.TryGetProperty("t", out var t) ? t.GetString() : x.TryGetProperty("card", out var c) ? c.GetString() : "you"))).ToList();

    private static void TwilightBoth()
    {
        using var ui = new Ui(UiOpts(transform: TwilightSetup));
        var prompt = PlayToTwilight(ui, out var view);
        var groups = prompt.GetProperty("groups").EnumerateArray().ToList();
        Assert(groups.Count == 2 && groups.Select(g => g.GetProperty("name").GetString()).SequenceEqual(new[] { "creature", "land" }),
            "the two kinds are named: " + prompt.GetRawText());
        Assert(prompt.GetProperty("rest").GetString() == "bottom", "the rest go to the bottom");
        var options = prompt.GetProperty("options").EnumerateArray().ToList();
        int First(int g) => groups[g].GetProperty("cards")[0].GetInt32();
        var taken = new[] { First(0), First(1) };
        int battlefield = prompt.GetProperty("destinations").EnumerateArray().Select(d => d.GetString()).ToList().IndexOf("battlefield");
        int On(string def, JsonElement v) => v.GetProperty("battlefield").EnumerateArray().Count(q => q.GetProperty("controller").GetInt32() == 0 && q.GetProperty("def").GetString() == def);
        var names = taken.Select(i => options[i].GetProperty("def").GetString()!).ToList();
        var before = names.Select(d => On(d, view)).ToList();

        ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = taken.Append(options.Count + battlefield) });

        using var doc = JsonDocument.Parse(ui.State());
        var after = doc.RootElement.GetProperty("view");
        Assert(after.GetProperty("prompt").ValueKind == JsonValueKind.Null || after.GetProperty("prompt").GetProperty("kind").GetString() != nameof(LibraryLookRequest), "the answer was accepted");
        for (int k = 0; k < 2; k++) Assert(On(names[k], after) == before[k] + 1, names[k] + " is on the battlefield");
        var lines = LogLines(doc.RootElement);
        Assert(lines.Any(l => l == "you took dragonborn_champion and forest from you library, onto the battlefield. The other 4 cards went to the bottom of your library in a random order."),
            "the log says what was taken and where it went: " + string.Join(" | ", lines.TakeLast(8)));
    }

    private static void KindNames()
    {
        static CardFactsView Facts(string text, params string[] types) =>
            new("x", "x", null, 0, types.ToImmutableArray(), ImmutableArray<string>.Empty, ImmutableArray<string>.Empty, null, null, ImmutableArray<string>.Empty, null, text);
        static List<string?> Names(string? source, params CardFactsView[][] groups) =>
            CardPicker.Names(groups.Select(g => g.Select(f => (CardFactsView?)f).ToList()).ToList(), source);
        var creature = Facts("", "Creature"); var land = Facts("", "Land"); var rock = Facts("", "Artifact"); var golem = Facts("", "Artifact", "Creature");
        var none = Array.Empty<CardFactsView>();
        const string Source = "Reveal the top six cards. You may put a creature card and a land card from among them into your hand.";
        Assert(Names(Source, none, new[] { land }).SequenceEqual(new[] { "creature", "land" }), "the card's words name an empty kind too");
        Assert(Names(Source, new[] { land }, new[] { rock }).SequenceEqual(new[] { "land", "artifact" }), "words that don't fit the cards are not used");
        Assert(Names(null, new[] { creature, golem }, new[] { rock }).SequenceEqual(new[] { "creature", "artifact" }), "without words: the shared type");
        Assert(Names(null, new[] { golem }, none).SequenceEqual(new string?[] { null, null }), "two types and no words: no name");
    }

    /// <summary>The human seat's library is Green Sun's Twilights, Forests and creatures, so any seed reaches the spell.</summary>
    private static Runner.Setup TwilightSetup(Runner.Setup s)
    {
        var decks = s.SeatDecks.ToList();
        var lib = Enumerable.Range(0, 99).Select(i => i % 3 == 0 ? "green_sun_s_twilight" : i % 3 == 1 ? "forest" : "dragonborn_champion").ToList();
        decks[0] = WithLibrary(decks[0], lib);
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    private static JsonElement PlayToTwilight(Ui ui, out JsonElement view) => PlayToLook(ui, "vrondiss", "green_sun_s_twilight", out view);

    /// <summary>Plays lands, then the spell (Twilight only once X can be 5), until the first look at cards.</summary>
    private static JsonElement PlayToLook(Ui ui, string deck, string spell, out JsonElement view)
    {
        ui.Post("/api/new", new { deck, seed = 1 });
        var seen = new SortedSet<string>();
        for (int step = 0; step < 2000; step++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            Assert(doc.RootElement.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game goes on");
            view = doc.RootElement.GetProperty("view").Clone();
            var prompt = view.GetProperty("prompt");
            string kind = prompt.GetProperty("kind").GetString()!;
            if (kind == nameof(LibraryLookRequest)) return prompt;
            seen.Add(kind);
            var options = prompt.TryGetProperty("options", out var o) ? o.EnumerateArray().ToList() : new();
            int? pick = null;
            if (kind == nameof(PriorityActionRequest))
            {
                int lands = view.GetProperty("battlefield").EnumerateArray().Count(p => p.GetProperty("controller").GetInt32() == 0);
                JsonElement? Of(string action, string def) => options.Where(x => x.GetProperty("action").GetString() == action && x.TryGetProperty("def", out var dd) && dd.GetString() == def).Select(x => (JsonElement?)x).FirstOrDefault();
                var now = view;
                int Have(string def) => now.GetProperty("battlefield").EnumerateArray().Count(p => p.GetProperty("controller").GetInt32() == 0 && p.GetProperty("def").GetString() == def);
                var act = Of("PlayLand", "forest") ?? (Have("mountain") <= Have("plains") ? Of("PlayLand", "mountain") ?? Of("PlayLand", "plains") : Of("PlayLand", "plains") ?? Of("PlayLand", "mountain"))
                    ?? (lands >= (spell == "green_sun_s_twilight" ? 6 : 3) ? Of("CastSpell", spell) : null)
                    ?? options.First(x => x.GetProperty("action").GetString() == "Pass");
                pick = act.GetProperty("i").GetInt32();
            }
            else if (kind == nameof(ChooseXRequest)) pick = options.Count - 1;
            else if (kind == nameof(EntryChoiceRequest))   // Herald's Horn: the creature type of the library's creatures
                pick = options.FirstOrDefault(x => x.GetProperty("label").GetString() == "Human") is { ValueKind: JsonValueKind.Object } h ? h.GetProperty("i").GetInt32() : null;
            if (pick is int i) ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = new[] { i } });
            else ClickFirst(ui, prompt);
        }
        throw new Exception("never reached a look with " + spell + "; asked: " + string.Join(", ", seen));
    }
}
