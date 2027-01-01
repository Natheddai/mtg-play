using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// Play 0.1.11 (ruling PLAY-2026-12-12-repin-0.3.39 part A): engine 0.3.39, PlayerApi 1.2.0 and 1.3.0. One test per §2
/// item; constructed requests where the pinned decks never reach the form.
/// </summary>
public static partial class Program
{
    private static void RepinTests()
    {
        Test("§2.1 entry choice: page form (reveal names the card, a type shows the word, None last) and both agents answer one of the strings", EntryChoiceForm);
        Test("§2.2 mana combinations: one button per combination, random-1 draws over Combinations (not NextInt(0)), random-2 as random-1", ManaCombinations);
        Test("§2.3 allocation labels: ByRule is \"Pay automatically\", HybridAs names each half", AllocationLabels);
        Test("§2.4 mana payment: a hybrid cost shows its symbols; both agents still pay by the engine's rule", HybridCostShown);
        Test("§2.5 tagged mana: the pool shows each pile with its source, restricted ones marked; a pool of piles is not \"nothing\"", PoolPiles);
        Test("§2.6 permanents: Chosen and back face up reach the page", ChosenTransformed);
        Test("§2.7 menus: the engine's sentence is the menu line; (ability n) only where two lines read the same", MenuSentence);
        Test("§2.7 menus, live: every ability offered in 30 random-2 games carries its sentence; a card with several (Skyship Stalker) reads each apart", MenuSentencesLive);
        Test("§2.8 targets: the engine's sentence heads the target prompt", TargetsSentence);
        Test("§2.9 card text: the hover text is CardFacts.Text; Abilities is not sent or shown twice", CardTextOnce);
        Test("§2.10 search, arrange, assign: the engine's sentence heads the search, cards are named; read back from a log they fall back", SearchNamed);
        Test("§2.10 P2 search: at a search prompt the searched names reach only the prompt, never the log, another seat's panel or the record (ablation)", SearchNamesP2);
        Test("§3 page game, double strike: Frodo with double strike and first strike deals combat damage in both steps (dain seed 0, scripted clicker); replays", DoubleStrikePageGame);
    }

    private static string PromptJson(DecisionRequest r, PlayerView v, Func<string, string?>? nameOf = null, SortedSet<string>? defs = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject(); w.WritePropertyName("p");
            Prompts.Write(w, r, v, defs ?? new SortedSet<string>(StringComparer.Ordinal), nameOf);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string AppJs() => File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));

    private static DecisionResponse PageAnswer(DecisionRequest r, params int[] pick)
    {
        var resp = Prompts.Answer(r, r.RequestId, pick, Array.Empty<int[]>(), out var err);
        Assert(resp != null, "the page's answer was refused: " + err);
        return resp!;
    }

    // ---------------------------------------------------------------- §2.1

    private static void EntryChoiceForm()
    {
        var v = BaseView();
        var hand = v.Self.Hand[0];
        var reveal = new EntryChoiceRequest(21, 0, 7001, "frodo_determined_hero", "reveal",
            ImmutableArray.Create(hand.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture)), true, "Reveal a card from your hand as it enters?");
        var defs = new SortedSet<string>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(PromptJson(reveal, v, defs: defs)))
        {
            var p = doc.RootElement.GetProperty("p");
            Eq(p.GetProperty("kind").GetString(), nameof(EntryChoiceRequest), "kind");
            Eq(p.GetProperty("mode").GetString(), "choice", "mode");
            Eq(p.GetProperty("def").GetString(), "frodo_determined_hero", "the entering card heads it");
            Eq(p.GetProperty("description").GetString(), "Reveal a card from your hand as it enters?", "Description as its text");
            var o = p.GetProperty("options");
            Eq(o.GetArrayLength(), 2, "one option and None");
            Eq(o[0].GetProperty("def").GetString(), hand.DefinitionId, "a reveal option names the hand card");
            Eq(o[1].GetProperty("label").GetString(), "None", "None last when AllowNone");
            Assert(defs.Contains(hand.DefinitionId) && defs.Contains("frodo_determined_hero"), "both cards' facts go with the prompt");
        }
        var copyView = v with { Battlefield = v.Battlefield.Add(Perm(v, 990001, "basilisk_collar", 1)) };
        var copy = new EntryChoiceRequest(22, 0, 7002, "x", "copy", ImmutableArray.Create("990001"), false, "Choose a permanent to copy.");
        using (var doc = JsonDocument.Parse(PromptJson(copy, copyView)))
            Eq(doc.RootElement.GetProperty("p").GetProperty("options")[0].GetProperty("def").GetString(), "basilisk_collar", "a copy option names the permanent");
        var type = new EntryChoiceRequest(23, 0, 7003, "x", "creatureType", ImmutableArray.Create("Dwarf", "Human"), false, "Choose a creature type.");
        using (var doc = JsonDocument.Parse(PromptJson(type, v)))
        {
            var o = doc.RootElement.GetProperty("p").GetProperty("options");
            Eq(o.GetArrayLength(), 2, "no None without AllowNone");
            Eq(o[1].GetProperty("label").GetString(), "Human", "a type shows the word");
        }
        Eq(((EntryChoiceResponse)PageAnswer(reveal, 1)).Choice, "none", "the page's None answers \"none\"");
        Eq(((EntryChoiceResponse)PageAnswer(type, 1)).Choice, "Human", "the page answers the option's string");
        Eq(Prompts.OptionCount(reveal), 2, "option count with None");

        foreach (var a in new IAgent[] { new RandomAgent(), new Random2Agent() })
        {
            var ctx = NewProbe(31).Ctx;
            var seen = new HashSet<string>();
            for (int i = 0; i < 200; i++)
            {
                var c = ((EntryChoiceResponse)a.Decide(reveal, ctx)).Choice;
                Assert(c == "none" || reveal.Options.Contains(c), $"{a.Name}: '{c}' is an option or none");
                seen.Add(c);
                var t = ((EntryChoiceResponse)a.Decide(type, ctx)).Choice;
                Assert(type.Options.Contains(t), $"{a.Name}: '{t}' is an option (no none without AllowNone)");
            }
            Assert(seen.Contains("none") && seen.Count == 2, $"{a.Name}: both the option and none are drawn");
        }
        var js = AppJs();
        Assert(js.Contains("case \"EntryChoiceRequest\":") && js.Contains("\"As \" + nameOf(p.def) + \" enters\"") && js.Contains("hint = plain(p.description)"),
            "app.js: the entry prompt is headed by the entering card, with Description as its text");
    }

    // ---------------------------------------------------------------- §2.2

    private static void ManaCombinations()
    {
        var v = BaseView();
        var combos = ImmutableArray.Create(ImmutableArray.Create(ManaColor.Red, ManaColor.Red), ImmutableArray.Create(ManaColor.Red, ManaColor.White));
        var r = new ManaChoiceRequest(41, 0, 5, 0, 2, ImmutableArray<ManaColor>.Empty, combos);
        using (var doc = JsonDocument.Parse(PromptJson(r, v)))
        {
            var p = doc.RootElement.GetProperty("p");
            Assert(p.GetProperty("combinations").GetBoolean(), "combinations flag");
            var o = p.GetProperty("options");
            Eq(o.GetArrayLength(), 2, "one button per combination");
            Eq(o[0].GetProperty("label").GetString(), "{R}{R}", "first combination");
            Eq(o[1].GetProperty("label").GetString(), "{R}{W}", "second combination");
        }
        Eq(((ManaChoiceResponse)PageAnswer(r, 1)).OptionIndex, 1, "the page's pick is the combination's index");
        Eq(RandomTable.ChoiceCount(r), 2, "random-1 draws over Combinations.Length (Options.Length is 0)");
        Eq(r.Options.Length, 0, "ablation: the 1.1.1 draw, NextInt(Options.Length), was NextInt(0)");
        foreach (var a in new IAgent[] { new RandomAgent(), new Random2Agent() })
        {
            var ctx = NewProbe(41).Ctx;
            var seen = new HashSet<int>();
            for (int i = 0; i < 100; i++)
            {
                int k = ((ManaChoiceResponse)a.Decide(r, ctx)).OptionIndex;
                Assert(k is 0 or 1, $"{a.Name}: index {k} in range");
                seen.Add(k);
            }
            Eq(seen.Count, 2, $"{a.Name}: both combinations are drawn");
        }
        // random-2 has no plan here, so it answers as random-1 with the same stream: draw for draw.
        var c1 = NewProbe(42).Ctx; var c2 = NewProbe(42).Ctx;
        var r1 = new RandomAgent(); var r2 = new Random2Agent();
        for (int i = 0; i < 20; i++)
            Eq(((ManaChoiceResponse)r2.Decide(r, c2)).OptionIndex, ((ManaChoiceResponse)r1.Decide(r, c1)).OptionIndex, $"random-2 as random-1, draw {i}");
        Assert(AppJs().Contains("p.combinations ? \"Choose the mana \""), "app.js: the combinations ask");
    }

    // ---------------------------------------------------------------- §2.3 and §2.4

    private static void AllocationLabels()
    {
        Eq(Prompts.AllocationText(new ManaAllocation(0, 0, 0, 0, 0, 0, ByRule: true)), "Pay automatically", "ByRule");
        Eq(Prompts.AllocationText(new ManaAllocation(0, 0, 0, 0, 0, 0)), "Pay nothing", "an empty allocation (not ByRule) keeps its label");
        var cost = new ManaCost(0, 0, 0, 0, 0, 0, 1, "R/W");
        string hy = Prompts.AllocationText(new ManaAllocation(0, 0, 0, 1, 0, 0, ImmutableArray.Create("R")), cost);
        Assert(hy.Contains("{R/W} paid with {R}"), "HybridAs names each half: " + hy);
        var v = BaseView();
        var r = new AbilityManaPaymentRequest(51, 0, 5, 0, cost, ManaPool.Empty,
            ImmutableArray.Create(new ManaAllocation(0, 0, 0, 0, 0, 0, ByRule: true), new ManaAllocation(1, 0, 0, 0, 0, 0, ImmutableArray.Create("W"))));
        using var doc = JsonDocument.Parse(PromptJson(r, v));
        var o = doc.RootElement.GetProperty("p").GetProperty("options");
        Eq(o[0].GetProperty("label").GetString(), "Pay automatically", "page label, ByRule");
        Assert(o[1].GetProperty("label").GetString()!.Contains("{R/W} paid with {W}"), "page label, HybridAs: " + o[1].GetProperty("label").GetString());
        Console.WriteLine($"  labels: \"{o[0].GetProperty("label").GetString()}\", \"{o[1].GetProperty("label").GetString()}\"");
    }

    private static void HybridCostShown()
    {
        var cost = new ManaCost(0, 0, 0, 0, 0, 0, 2, "R/W");
        string t = HumanSeatView.CostText(cost);
        Assert(t.Contains("{R/W}") && t.StartsWith("{2}", StringComparison.Ordinal), "a hybrid cost shows its symbols: " + t);
        Eq(HumanSeatView.CostText(new ManaCost(2, 0, 0, 0, 0, 0, 1)), "{1}{W}{W}", "a cost with no hybrid is unchanged");
        Eq(HumanSeatView.CostText(ManaCost.Zero), "{0}", "a zero cost is unchanged");
        var r = new ManaPaymentRequest(61, 0, cost, ManaPool.Empty, 101, "x");
        foreach (var a in new IAgent[] { new RandomAgent(), new Random2Agent() })
        {
            var resp = (ManaPaymentResponse)a.Decide(r, NewProbe(61).Ctx);
            Assert(resp.GenericFrom == null && resp.HybridAs == null && resp.FromPiles == null, $"{a.Name}: GenericFrom, HybridAs and FromPiles left to the engine's rule");
        }
        var page = (ManaPaymentResponse)PageAnswer(r, 0);
        Assert(page.GenericFrom == null && page.HybridAs == null && page.FromPiles == null, "the page leaves them to the engine's rule too");
        Console.WriteLine("  cost shown: " + t);
    }

    // ---------------------------------------------------------------- §2.5 and §2.6

    private static void PoolPiles()
    {
        var pool = new ManaPool(0, 0, 0, 0, 0, 0, ImmutableArray.Create(new ManaPile(ManaColor.Red, 2, "fili_and_kili", 0, true), new ManaPile(ManaColor.White, 1, "gimli", 0)));
        string? Name(string d) => d == "fili_and_kili" ? "Fíli and Kíli" : null;
        Eq(Prompts.PoolText(pool, Name), "{R}{R} from Fíli and Kíli, restricted, {W} from gimli", "pool text with piles");
        Assert(Prompts.PoolText(pool) != "nothing", "a pool that holds only piles is not shown as empty");
        Eq(Prompts.PoolText(new ManaPool(1, 0, 0, 0, 0, 0)), "{W}", "a pool with no piles is unchanged");
        var defs = new SortedSet<string>(StringComparer.Ordinal);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); HumanSeatView.WritePool(w, "manaPool", pool, defs); w.WriteEndObject(); }
        using var doc = JsonDocument.Parse(ms.ToArray());
        var piles = doc.RootElement.GetProperty("manaPool").GetProperty("piles");
        Eq(piles.GetArrayLength(), 2, "two piles");
        Eq(piles[0].GetProperty("mana").GetString(), "{R}{R}", "mana");
        Eq(piles[0].GetProperty("def").GetString(), "fili_and_kili", "source");
        Assert(piles[0].GetProperty("restricted").GetBoolean() && !piles[1].GetProperty("restricted").GetBoolean(), "restricted marked");
        Assert(defs.Contains("fili_and_kili"), "the source's facts go with the view, so the page can name it");
        var js = AppJs();
        Assert(js.Contains("function pileText(pl) { return pl.mana + \" from \" + nameOf(pl.def) + (pl.restricted ? \", restricted\" : \"\") + (pl.kept ? \", kept until the turn ends\" : \"\"); }")
            && js.Contains("(pool.piles || []).length"), "app.js: the pool shows each pile");
    }

    private static void ChosenTransformed()
    {
        var v = BaseView();
        string Json(PermanentView p)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) HumanSeatView.WritePermanent(w, p, new SortedSet<string>(StringComparer.Ordinal));
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        var plain = Perm(v, 990002, "gimli", 0);
        using (var doc = JsonDocument.Parse(Json(plain with { Chosen = "Dwarf", Transformed = true })))
        {
            Eq(doc.RootElement.GetProperty("chosen").GetString(), "Dwarf", "Chosen");
            Assert(doc.RootElement.GetProperty("transformed").GetBoolean(), "Transformed");
        }
        using (var doc = JsonDocument.Parse(Json(plain)))
        {
            Eq(doc.RootElement.GetProperty("chosen").ValueKind, JsonValueKind.Null, "no choice");
            Assert(!doc.RootElement.GetProperty("transformed").GetBoolean(), "front face up");
        }
        var js = AppJs();
        Assert(js.Contains("\"Chosen: \" + (COLOR_WORDS[p.chosen] || p.chosen)") && js.Contains("\"back face up\""), "app.js: the tags on the permanent");
    }

    // ---------------------------------------------------------------- §2.7, §2.8, §2.9

    private static void MenuSentence()
    {
        var v = BaseView();
        var hand = v.Self.Hand[0];
        const string channel = "From your hand — {2}, Discard Sunblade Samurai: Search your library for a basic Plains card, reveal it, put it into your hand, then shuffle.";
        var act = new AvailableAction(PriorityActionType.ActivateAbility, hand.ObjectId, hand.DefinitionId, 0) { Payable = true, Affordable = true, Sentence = channel };
        var old = new AvailableAction(PriorityActionType.ActivateAbility, 999999, "basilisk_collar", 0) { Payable = true, Affordable = true };
        var pr = new PriorityActionRequest(71, 0, TurnStep.Main1, true, ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0), act, old));
        using (var doc = JsonDocument.Parse(PromptJson(pr, v)))
        {
            var o = doc.RootElement.GetProperty("p").GetProperty("options");
            Eq(o[1].GetProperty("sentence").GetString(), channel, "the sentence reaches the page");
            Assert(!o[2].TryGetProperty("sentence", out _), "no sentence (read back from a log): none sent, the page keeps today's label");
        }
        var js = AppJs();
        Assert(js.Contains("if (a.sentence) {") && js.Contains("return a.sentence + (twin ? \" (ability \" + (a.ability + 1) + \")\" : \"\");")
            && js.Contains("o.sentence === a.sentence && o.def === a.def"), "app.js: the sentence is the line; (ability n) only for two lines that read the same");
        Assert(js.Contains("\"Use \" + n + \" from your hand\""), "app.js: today's label stays for an action with no sentence");
    }

    private static void TargetsSentence()
    {
        var v = BaseView();
        const string s = "Choose the target for Basilisk Collar: Equip {2}: Attach Basilisk Collar to target creature you control. Activate only as a sorcery.";
        var opts = ImmutableArray.Create(new TargetOption(TargetType.Player, 1, "p1", ManaCost.Zero));
        var r = new AbilityTargetsRequest(81, 0, 5, 0, "Choose the target for Basilisk Collar: Attach targetCreatureYouControl.", opts, null) { Sentence = s };
        using (var doc = JsonDocument.Parse(PromptJson(r, v)))
            Eq(doc.RootElement.GetProperty("p").GetProperty("sentence").GetString(), s, "sentence");
        using (var doc = JsonDocument.Parse(PromptJson(r with { Sentence = null }, v)))
            Assert(!doc.RootElement.GetProperty("p").TryGetProperty("sentence", out _), "read back: no sentence, the description stays");
        Assert(AppJs().Contains("if (p.sentence) ask = plain(p.sentence);"), "app.js: the sentence heads the target prompt");
    }

    private static void CardTextOnce()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var seat = ui.Server.Game!.SeatHandle(0);
        var f = seat.CardFacts("basilisk_collar");
        Assert(f != null && !f.Abilities.IsDefaultOrEmpty && f.Text.Length > 0, "the engine gives Abilities and Text");
        using var doc = JsonDocument.Parse(ui.State());
        var cards = doc.RootElement.GetProperty("view").GetProperty("cards");
        foreach (var c in cards.EnumerateObject())
            Assert(!c.Value.TryGetProperty("abilities", out _) && c.Value.TryGetProperty("text", out _), "facts carry text, not Abilities as well: " + c.Name);
        var js = AppJs();
        // The pointed card is a whole card face; its one rules line is the card's (or permanent's) text less the header.
        Assert(!js.Contains("f.abilities") && !js.Contains(".abilities") && js.Contains("const text = (p && p.text) || (f && f.text) || \"\";")
            && js.Split("el(\"span\", { class: \"kw\" }, rules)").Length == 2 && js.Contains("cardBody(def, p, true)"), "app.js: the hover text is the card's text, once");
    }

    // ---------------------------------------------------------------- §2.10

    private static void SearchNamed()
    {
        var v = BaseView();
        const string sentence = "Find up to one Aura or Equipment card. Reveal it and put it into your hand, then shuffle.";
        var s = new SearchLibraryRequest(91, 0, 3, 0, ImmutableArray.Create(5001, 5002, 5003), ImmutableArray.Create(5001, 5003), 0, 1, "an Aura or Equipment card")
        { Sentence = sentence, CardDefinitions = ImmutableArray.Create("basilisk_collar", "plains", "swiftfoot_boots") };
        var defs = new SortedSet<string>(StringComparer.Ordinal);
        string json = PromptJson(s, v, defs: defs);
        using (var doc = JsonDocument.Parse(json))
        {
            var p = doc.RootElement.GetProperty("p");
            Eq(p.GetProperty("heading").GetString(), sentence, "the sentence replaces the heading (it says \"up to\")");
            var o = p.GetProperty("options");
            Eq(o[0].GetProperty("def").GetString(), "basilisk_collar", "eligible card 1 named from CardDefinitions");
            Eq(o[1].GetProperty("def").GetString(), "swiftfoot_boots", "eligible card 2: CardDefinitions in Cards' order, not Eligible's");
            Assert(!json.Contains("Matching card"), "no \"Matching card n\" labels");
            Assert(defs.Contains("swiftfoot_boots") && !defs.Contains("plains"), "only eligible cards' facts go with the prompt");
        }
        Eq(Prompts.SearchSentenceHeading("Find a Dwarf card. Put it into your hand.", 0, 1), "Find a Dwarf card. Put it into your hand. You may take none.", "You may take none. added where the sentence doesn't say it");
        Eq(Prompts.SearchSentenceHeading("Find a basic Plains card.", 1, 1), "Find a basic Plains card.", "nothing added when one is required");
        using (var doc = JsonDocument.Parse(PromptJson(s with { Sentence = null, CardDefinitions = ImmutableArray<string>.Empty }, v)))
        {
            var p = doc.RootElement.GetProperty("p");
            Eq(p.GetProperty("heading").GetString(), "Search your library: take up to 1 card. You may take none.", "read back: today's heading");
            Eq(p.GetProperty("options")[1].GetProperty("label").GetString(), "Card 2", "read back: numbered");
        }
        var arr = new ArrangeLibraryTopRequest(92, 0, 3, ImmutableArray.Create(6001, 6002)) { CardDefinitions = ImmutableArray.Create("gimli", "thorin") };
        using (var doc = JsonDocument.Parse(PromptJson(arr, v)))
            Eq(doc.RootElement.GetProperty("p").GetProperty("options")[1].GetProperty("def").GetString(), "thorin", "arrange names its cards");
        var asg = new AssignFoundCardsRequest(93, 0, 3, ImmutableArray.Create(6003), ImmutableArray.Create("hand")) { CardDefinitions = ImmutableArray.Create("gimli") };
        using (var doc = JsonDocument.Parse(PromptJson(asg, v)))
            Eq(doc.RootElement.GetProperty("p").GetProperty("options")[0].GetProperty("def").GetString(), "gimli", "assign names its cards");
        var js = AppJs();
        Assert(!js.Contains("the next engine update names them") && js.Contains("function cardBtn(def, label, f, cls)") && js.Contains("Object.assign(on, cardEvents(def, null, null))") && js.Contains("mouseenter: () => pointAt(def, p, key)"),
            "app.js: no numbered-cards hint; option buttons that name a card show its text");
    }
}

public static partial class Program
{
    // ---------------------------------------------------------------- §2.10 P2 for search names

    /// <summary>The page game where seat 0 (the human) is first asked to search its library (found by trying the decks).</summary>
    private static readonly (string Deck, ulong Seed, bool Bold) SearchGame = ("frodo", 1, true);

    /// <summary>
    /// Plays the page game through HTTP to seat 0's first SearchLibraryRequest; returns the /api/state body there
    /// (null if the game ends first).
    /// </summary>
    private static string? ToSearch(Ui ui)
    {
        ui.Post("/api/new", new { deck = SearchGame.Deck, seed = SearchGame.Seed });
        for (int n = 0; n < 50000; n++)
        {
            string body = ui.State();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) return null;
            var view = root.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            if (prompt.GetProperty("kind").GetString() == nameof(SearchLibraryRequest)) return body;
            var (p, q) = SearchGame.Bold ? Bold(prompt, view) : Prompts.FirstOption(prompt);
            var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = p, pairs = q });
            if (!res.GetProperty("ok").GetBoolean()) ClickFirst(ui, prompt);
        }
        throw new Exception("no search in 50,000 answers");
    }

    private static void CollectDefs(JsonElement e, ICollection<string> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                    if ((p.Name is "def" or "card") && p.Value.ValueKind == JsonValueKind.String) into.Add(p.Value.GetString()!);
                    else CollectDefs(p.Value, into);
                break;
            case JsonValueKind.Array: foreach (var x in e.EnumerateArray()) CollectDefs(x, into); break;
        }
    }

    /// <summary>
    /// The searched cards that only the search shows (named by the prompt and by nothing else the page shows), and the
    /// first place outside the prompt that names one of them: the log (its lines and card facts), another seat's panel.
    /// </summary>
    private static (List<string> Only, List<string> Names, string? Leak) SearchLeak(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var view = doc.RootElement.GetProperty("view");
        var searched = new List<string>();
        CollectDefs(view.GetProperty("prompt").GetProperty("options"), searched);
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in view.EnumerateObject())
            if (p.Name is not ("prompt" or "cards")) CollectDefs(p.Value, shown);
        var only = searched.Where(d => !shown.Contains(d)).Distinct().ToList();
        var cards = view.GetProperty("cards");
        var names = only.Select(d => cards.GetProperty(d).GetProperty("name").GetString()!).ToList();
        string log = doc.RootElement.GetProperty("log").GetRawText();
        string seats = view.GetProperty("seats").GetRawText();
        foreach (var (d, nm) in only.Zip(names))
        {
            if (log.Contains("\"" + d + "\"", StringComparison.Ordinal)) return (only, names, $"the log names {d}");
            if (log.Contains(nm, StringComparison.Ordinal)) return (only, names, $"the log carries the name {nm}");
            if (seats.Contains("\"" + d + "\"", StringComparison.Ordinal) || seats.Contains(nm, StringComparison.Ordinal)) return (only, names, $"a seat's panel names {d}");
        }
        return (only, names, null);
    }

    private static void SearchNamesP2()
    {
        string recs = Path.Combine(Path.GetTempPath(), "mtgplay-search-p2-" + Environment.ProcessId + ".jsonl");
        File.Delete(recs);
        string body;
        (List<string> Only, List<string> Names, string? Leak) a;
        using (var ui = new Ui(UiOpts(records: recs)))
        {
            body = ToSearch(ui) ?? throw new Exception($"{SearchGame}: the game ended before seat 0 searched");
            a = SearchLeak(body);
            using (var doc = JsonDocument.Parse(body))
            {
                var p = doc.RootElement.GetProperty("view").GetProperty("prompt");
                Assert(p.GetProperty("named").GetBoolean(), "the live search carries the engine's sentence and names");
                Console.WriteLine($"  {SearchGame.Deck} seed {SearchGame.Seed}: \"{p.GetProperty("heading").GetString()}\"; {p.GetProperty("options").GetArrayLength()} eligible, " +
                                  $"{a.Only.Count} named only by the search (e.g. {string.Join(", ", a.Names.Take(3))})");
            }
            Assert(a.Only.Count > 0, "the search names a card the page shows nowhere else");
            Assert(a.Leak == null, a.Leak ?? "");
            // The record: the human concedes at the search; the others finish; the record line names none of them.
            ui.Post("/api/concede", new { });
            for (int n = 0; n < 2000; n++)
            {
                using var doc = JsonDocument.Parse(ui.State());
                if (doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
                Thread.Sleep(20);
            }
        }
        var line = File.ReadAllText(recs);
        File.Delete(recs);
        Assert(line.Length > 0, "the record was written");
        foreach (var (d, nm) in a.Only.Zip(a.Names))
            Assert(!line.Contains(d, StringComparison.Ordinal) && !line.Contains(nm, StringComparison.Ordinal), "the record names " + d);
        Assert(!line.Contains("entence", StringComparison.Ordinal) && !line.Contains("ardDefinitions", StringComparison.Ordinal), "the record carries no sentence or card definitions");

        // Ablation: a test-only log line built from the pending search's names must be caught.
        string? Debug(Runner.Session s) =>
            s.SeatHandle(0).Pending() is SearchLibraryRequest r && !r.CardDefinitions.IsDefaultOrEmpty
                ? "searched: " + string.Join(", ", r.CardDefinitions.Select(d => s.SeatHandle(0).CardFacts(d)?.Name ?? d)) : null;
        using (var ui = new Ui(UiOpts() with { DebugLogLine = Debug }))
        {
            string b = ToSearch(ui)!;
            var x = SearchLeak(b);
            Assert(x.Leak != null, "ablation: a log line carrying the searched names must be caught");
            Console.WriteLine("  ablation caught: " + x.Leak);
        }
    }
}

public static partial class Program
{
    /// <summary>random-2, recording every priority request's ActivateAbility actions as the page would list them.</summary>
    private sealed class SentenceProbe : IAgent
    {
        private readonly Random2Agent _inner = new();
        public readonly List<string> Missing = new();
        public readonly List<string> Clashes = new();
        public readonly SortedDictionary<string, SortedSet<string>> Several = new(StringComparer.Ordinal);
        public int Checked;
        public string Name => Random2Agent.AgentName;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c)
        {
            if (r is PriorityActionRequest pr)
            {
                var acts = pr.Available.Where(a => a.Type == PriorityActionType.ActivateAbility).ToList();
                foreach (var a in acts)
                {
                    Checked++;
                    if (string.IsNullOrEmpty(a.Sentence)) Missing.Add($"{a.DefinitionId}#{a.AbilityIndex}");
                }
                foreach (var g in acts.GroupBy(a => a.CardObjectId).Where(g => g.Count() > 1))
                {
                    // The page's own prompt for this request: each of the card's options carries its own sentence.
                    using var ms = new MemoryStream();
                    using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); HumanSeatView.Write(w, c.Me); w.WriteEndObject(); }
                    using var doc = JsonDocument.Parse(ms.ToArray());
                    var lines = doc.RootElement.GetProperty("prompt").GetProperty("options").EnumerateArray()
                        .Where(o => o.GetProperty("action").GetString() == "ActivateAbility" && o.TryGetProperty("oid", out var oid) && oid.GetInt32() == g.Key)
                        .Select(o => o.TryGetProperty("sentence", out var s) ? s.GetString()! : "").ToList();
                    string def = g.First().DefinitionId;
                    if (lines.Count != g.Count() || lines.Distinct().Count() != lines.Count) Clashes.Add($"{def}: {string.Join(" | ", lines)}");
                    lock (Several) { if (!Several.TryGetValue(def, out var set)) Several[def] = set = new(StringComparer.Ordinal); foreach (var l in lines) set.Add(l); }
                }
            }
            return _inner.Decide(r, c);
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    private static void MenuSentencesLive()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var seats = new SentenceProbe[30][];
        System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(Enumerable.Range(0, 30).ToArray(), loadBalance: true),
            new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var agents = seats[i] = Enumerable.Range(0, 4).Select(_ => new SentenceProbe()).ToArray();
            var g = Runner.PlayGame(setup, agents.Cast<IAgent>().ToArray(), (ulong)i, new RunOptions(), keepLog: false);
            Assert(g.AgentError == null, $"game {i}: {g.AgentError}");
        });
        var probes = seats.SelectMany(x => x).ToList();
        int n = probes.Sum(p => p.Checked);
        var missing = probes.SelectMany(p => p.Missing).Distinct().ToList();
        var clashes = probes.SelectMany(p => p.Clashes).Distinct().ToList();
        var several = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var p in probes) foreach (var (d, set) in p.Several) { if (!several.TryGetValue(d, out var s)) several[d] = s = new(StringComparer.Ordinal); s.UnionWith(set); }
        Console.WriteLine($"  {n} ability entries checked; cards offering several at once: {string.Join(", ", several.Keys)}");
        if (several.TryGetValue("skyship_stalker", out var sky)) Console.WriteLine("  skyship_stalker: " + string.Join(" | ", sky));
        Assert(n > 0, "the games offer abilities");
        Assert(missing.Count == 0, "an ability entry with no sentence: " + string.Join(", ", missing.Take(5)));
        Assert(clashes.Count == 0, "two abilities of one card read the same on the page: " + string.Join("; ", clashes.Take(3)));
        Assert(several.ContainsKey("skyship_stalker") && sky!.Count >= 3, "Skyship Stalker's three {R} abilities each have their own line");
    }
}

public static partial class Program
{
    /// <summary>
    /// §3: the page game through its own HTTP calls (the scripted clicker, the Dain deck at seat 0, seed 17) in which a
    /// creature with double strike and first strike (Frodo, Determined Hero, a bot's commander, equipped) attacks
    /// unblocked and its player loses life in the first-strike damage step and again in the regular one (510.4).
    /// </summary>
    private static void DoubleStrikePageGame()
    {
        // Play 0.6.0's decks, kept as a fixture: seed 0 of the 0.7.0 decks (and of seeds 1-40) never has such an attack.
        using var ui = new Ui(new UiOptions { Port = 0, DecksDir = Path.Combine(Root, "tests", "fixtures", "decks-0.6.0") });
        ui.Post("/api/new", new { deck = "dain", seed = 0 });
        // (turn, defending seat) -> life by step, read from the page's own view while an unblocked double striker with
        // first strike attacks.
        var life = new SortedDictionary<(int, int), SortedDictionary<string, int>>();
        // The page's log lines by their index (decks cfe9a2f: seed 0's double strike is lethal, so the defender is never
        // asked in the regular damage step and only the log shows that step's damage).
        var log = new SortedDictionary<int, (int Turn, string Kind, string Text, int? Seat)>();
        var who = new Dictionary<(int, int), string>();
        JsonElement final = default;
        for (int n = 0; n < 50000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            var view = root.GetProperty("view");
            var lg = root.GetProperty("log");
            var lines = lg.GetProperty("lines").EnumerateArray().ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                var parts = lines[i].GetProperty("parts").EnumerateArray().ToList();
                int? seatPart = parts.Where(x => x.TryGetProperty("seat", out _)).Select(x => (int?)x.GetProperty("seat").GetInt32()).FirstOrDefault();
                log[lg.GetProperty("total").GetInt32() - lines.Count + i] = (lines[i].GetProperty("turn").GetInt32(), lines[i].GetProperty("kind").GetString()!,
                    string.Concat(parts.Where(x => x.TryGetProperty("t", out _)).Select(x => x.GetProperty("t").GetString())), seatPart);
            }
            if (root.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) { final = root.Clone(); break; }
            string step = view.GetProperty("step").GetString()!;
            if (step is "DeclareBlockers" or "FirstStrikeDamage" or "CombatDamage")
            {
                var bf = view.GetProperty("battlefield").EnumerateArray().ToList();
                foreach (var p in bf)
                {
                    if (p.GetProperty("attacking").ValueKind != JsonValueKind.Number) continue;
                    var kw = p.GetProperty("keywords").EnumerateArray().Select(k => k.GetString()).ToList();
                    if (!kw.Contains("double_strike") || !kw.Contains("first_strike")) continue;
                    int oid = p.GetProperty("oid").GetInt32();
                    bool blocked = bf.Any(b => b.GetProperty("blocking").EnumerateArray().Any(x => x.GetProperty("oid").GetInt32() == oid));
                    if (blocked) continue;
                    int seat = p.GetProperty("attacking").GetInt32();
                    var key = (view.GetProperty("turn").GetInt32(), seat);
                    if (!life.TryGetValue(key, out var byStep)) life[key] = byStep = new(StringComparer.Ordinal);
                    byStep.TryAdd(step, view.GetProperty("seats")[seat].GetProperty("life").GetInt32());
                    who[key] = view.GetProperty("cards").GetProperty(p.GetProperty("def").GetString()!).GetProperty("name").GetString()!;
                }
            }
            ClickFirst(ui, view.GetProperty("prompt"));
        }
        Assert(final.ValueKind == JsonValueKind.Object, "the game ends");
        // Both steps hurt the defender: by its life in each step on the page, or (when the regular damage kills it) by
        // the log's lines for that turn: a life loss after "first-strike damage" and another after "combat damage".
        bool LogShowsBoth((int Turn, int Seat) k)
        {
            string? step = null;
            bool first = false, regular = false;
            foreach (var l in log.Values.Where(x => x.Turn == k.Turn))
            {
                if (l.Kind == "step") step = l.Text;
                else if (l.Kind == "event" && l.Seat == k.Seat && l.Text.Contains(" lost ") && l.Text.Contains(" life ("))
                {
                    if (step == "first-strike damage") first = true;
                    if (step == "combat damage" && first) regular = true;
                }
            }
            return regular;
        }
        var both = life.Where(k => k.Value.TryGetValue("DeclareBlockers", out var a) && k.Value.TryGetValue("FirstStrikeDamage", out var f) && f < a
                                   && ((k.Value.TryGetValue("CombatDamage", out var c) && c < f) || LogShowsBoth(k.Key))).ToList();
        foreach (var (k, v) in life)
            Console.WriteLine($"  turn {k.Item1}, {who[k]} attacks seat {k.Item2 + 1}: life " + string.Join(" -> ", new[] { "DeclareBlockers", "FirstStrikeDamage", "CombatDamage" }
                .Where(v.ContainsKey).Select(x => $"{v[x]} ({x})")));
        Assert(both.Count > 0, "an unblocked double striker with first strike deals damage in both combat damage steps");
        Assert(final.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays from its log (P4)");
    }
}
