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
    }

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
        var lines = doc.RootElement.GetProperty("log").GetProperty("lines").EnumerateArray()
            .Select(l => string.Concat(l.GetProperty("parts").EnumerateArray().Select(x => x.TryGetProperty("t", out var t) ? t.GetString() : x.TryGetProperty("card", out var c) ? c.GetString() : "you"))).ToList();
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

    private static JsonElement PlayToTwilight(Ui ui, out JsonElement view)
    {
        ui.Post("/api/new", new { deck = "vrondiss", seed = 1 });
        for (int step = 0; step < 2000; step++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            Assert(doc.RootElement.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game goes on");
            view = doc.RootElement.GetProperty("view").Clone();
            var prompt = view.GetProperty("prompt");
            string kind = prompt.GetProperty("kind").GetString()!;
            if (kind == nameof(LibraryLookRequest)) return prompt;
            var options = prompt.TryGetProperty("options", out var o) ? o.EnumerateArray().ToList() : new();
            int? pick = null;
            if (kind == nameof(PriorityActionRequest))
            {
                int lands = view.GetProperty("battlefield").EnumerateArray().Count(p => p.GetProperty("controller").GetInt32() == 0);
                JsonElement? Of(string action, string def) => options.Where(x => x.GetProperty("action").GetString() == action && x.TryGetProperty("def", out var dd) && dd.GetString() == def).Select(x => (JsonElement?)x).FirstOrDefault();
                var act = Of("PlayLand", "forest") ?? (lands >= 6 ? Of("CastSpell", "green_sun_s_twilight") : null)
                    ?? options.First(x => x.GetProperty("action").GetString() == "Pass");
                pick = act.GetProperty("i").GetInt32();
            }
            else if (kind == nameof(ChooseXRequest)) pick = options.Count - 1;
            if (pick is int i) ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = new[] { i } });
            else ClickFirst(ui, prompt);
        }
        throw new Exception("never reached Green Sun's Twilight");
    }
}
