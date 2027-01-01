using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// PlayerApi 1.1.1 (engine 0.3.37, ruling PLAY-2026-12-12-repin-0.3.37 §1-§2): a triggered ability's
/// <c>AbilityTargetsRequest</c> may offer a player or a permanent of any controller. Wrathful Red Dragon (Vrondiss's
/// deck): "Whenever a Dragon you control is dealt damage, it deals that much damage to any target that isn't a Dragon."
/// Seat 0 (vrondiss) draws Mountains, Forests and Wrathful Red Dragons; seat 1 (dain) casts Dwarven Maulers and attacks;
/// the human blocks with a Dragon, the Mauler deals it damage, and the trigger asks for "any target" (CR 115.4):
/// players and creatures of every seat, no Dragon. Played through the page's HTTP surface; the human picks an opponent
/// (a player option) and that player loses the damage. Then random-1 and random-2 meet the same request on the same board.
/// </summary>
public static partial class Program
{
    private static void TriggerTargetTests()
    {
        Test("1.1.1 page: Wrathful Red Dragon's trigger offers players and other seats' creatures, no Dragon; the human picks an opponent, who takes the damage; replays", WrathfulOntoPlayer);
        Test("0.13.0 page: a card with nothing legal to target is named with the engine's reason; a colour chosen on resolution is logged; a search with nothing to find asks with no options", NothingToTargetAndPublicChoice);
        Test("0.13.0 page: an effect that rests on a chosen colour is in the view while it lasts", ChosenEffectOnScreen);
        Test("1.1.1 agents: random-1 and random-2 answer Wrathful Red Dragon's trigger (a player option among them); games replay", WrathfulAgents);
        Test("1.1.1 page (O-17): Arcane Encyclopedia's untargeted {3} activation, sent with an empty pool, is asked a ManaSourcesRequest (no rejection); Tap for me pays it and it draws; replays", EncyclopediaPaysWhileActivating);
    }

    private const string Wrathful = "wrathful_red_dragon", VrondissId = "vrondiss_rage_of_ancients";

    private static Runner.Setup DragonBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        decks[0] = WithLibrary(decks[0], Enumerable.Repeat("mountain", 32).Concat(Enumerable.Repeat("forest", 27))
            .Concat(Enumerable.Repeat(Wrathful, 40)).ToList());
        // Seat 1 (dain): Mountains and Dwarven Maulers ({R}, 2/1) to attack with.
        decks[1] = WithLibrary(decks[1], Enumerable.Repeat("mountain", 50).Concat(Enumerable.Repeat(Mauler, 49)).ToList());
        for (int i = 2; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    internal const int WrathfulSeed = 0;

    /// <summary>Seat 0: Plains, Swords to Plowshares (no creature ever arrives) and Brave the Elements; the others only lands.</summary>
    private static Runner.Setup EmptyTableBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        decks[0] = WithLibrary(decks[0], Enumerable.Range(0, 99).Select(k => (k % 3) switch
        { 0 => "plains", 1 => "swords_to_plowshares", _ => "brave_the_elements" }).ToList());
        for (int i = 1; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    /// <summary>The same with a Devoted Retainer ({W}) in place of Swords, so that Brave the Elements covers a creature.</summary>
    private static Runner.Setup CoveredCreatureBoard(Runner.Setup s)
    {
        var t = EmptyTableBoard(s);
        var decks = t.SeatDecks.ToList();
        decks[0] = WithLibrary(decks[0], decks[0].Library.Select(c => c == "swords_to_plowshares" ? "devoted_retainer" : c).ToList());
        return new Runner.Setup { SeatDecks = decks, Decks = t.Decks, Cards = t.Cards };
    }

    private static void ChosenEffectOnScreen()
    {
        using var ui = new UiServerHandle(CoveredCreatureBoard);
        ui.New("frodo", 2000);
        bool creature = false, cast = false;
        for (int n = 0; n < 200; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var view = doc.RootElement.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            if (view.TryGetProperty("chosenEffects", out var effects))
            {
                var e = effects[0];
                Eq(e.GetProperty("def").GetString(), "brave_the_elements", "the effect's card");
                Eq(e.GetProperty("chosen").GetString(), "W", "the chosen colour");
                Assert(e.GetProperty("affected").GetArrayLength() > 0, "the creature it covers");
                return;
            }
            var opts = prompt.GetProperty("options").EnumerateArray().ToList();
            var (pick, pairs) = Prompts.FirstOption(prompt);
            if (prompt.GetProperty("kind").GetString() == nameof(PriorityActionRequest))
            {
                int Find(string action, string? def = null) => opts.FindIndex(o => o.GetProperty("action").GetString() == action
                    && (def == null || o.GetProperty("def").GetString() == def) && (action != "CastSpell" || o.GetProperty("affordable").GetBoolean()));
                int land = Find("PlayLand"), retainer = Find("CastSpell", "devoted_retainer"), brave = Find("CastSpell", "brave_the_elements");
                if (land >= 0) pick = new[] { land };
                else if (retainer >= 0 && !creature) { pick = new[] { retainer }; creature = true; }
                else if (brave >= 0 && creature && !cast && view.GetProperty("battlefield").EnumerateArray().Any(x => x.GetProperty("def").GetString() == "devoted_retainer"))
                { pick = new[] { brave }; cast = true; }
                else pick = new[] { Find("Pass") };
            }
            Assert(ui.Answer(prompt.GetProperty("requestId").GetInt32(), pick, pairs), "answer refused: " + prompt);
        }
        throw new Exception($"no effect in the view (creature cast {creature}, Brave cast {cast})");
    }

    private static void NothingToTargetAndPublicChoice()
    {
        using var ui = new UiServerHandle(EmptyTableBoard);
        ui.New("frodo", 2000);
        bool told = false, cast = false, chosen = false;
        for (int n = 0; n < 200 && !chosen; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var view = doc.RootElement.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            if (view.TryGetProperty("noTargets", out var none))
                told |= none.EnumerateArray().Any(x => x.GetProperty("def").GetString() == "swords_to_plowshares" && x.GetProperty("reason").GetString()!.Length > 0);
            chosen = doc.RootElement.GetProperty("log").ToString().Contains("chose white for");
            if (chosen) break;
            var opts = prompt.GetProperty("options").EnumerateArray().ToList();
            var (pick, pairs) = Prompts.FirstOption(prompt);
            if (prompt.GetProperty("kind").GetString() == nameof(PriorityActionRequest))
            {
                int Find(Func<JsonElement, bool> f) => opts.FindIndex(o => f(o));
                int land = Find(o => o.GetProperty("action").GetString() == "PlayLand");
                int brave = Find(o => o.GetProperty("action").GetString() == "CastSpell" && o.GetProperty("def").GetString() == "brave_the_elements"
                    && o.GetProperty("affordable").GetBoolean());
                if (land >= 0) pick = new[] { land };
                else if (brave >= 0 && !cast) { pick = new[] { brave }; cast = true; }
                else pick = new[] { Find(o => o.GetProperty("action").GetString() == "Pass") };
            }
            Assert(ui.Answer(prompt.GetProperty("requestId").GetInt32(), pick, pairs), "answer refused: " + prompt);
        }
        Assert(told, "Swords to Plowshares was never named as having nothing to target");
        Assert(cast && chosen, "no colour choice in the log");
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("There is nothing to find."), "app.js: a search with nothing to find says so");
    }

    private static bool IsDragon(string? def) => def == Wrathful || def == VrondissId;

    /// <summary>The scripted player: play a land, cast Wrathful Red Dragons, never attack, block a Mauler with a Dragon.</summary>
    private static (int[] Pick, int[][] Pairs)? WrathfulPick(JsonElement view, JsonElement prompt)
    {
        string kind = prompt.GetProperty("kind").GetString()!;
        var opts = prompt.GetProperty("options").EnumerateArray().ToList();
        if (kind == nameof(DeclareBlockersRequest))
        {
            foreach (var b in opts)
            {
                if (!IsDragon(DefOf(view, b.GetProperty("oid").GetInt32()))) continue;
                var atk = b.GetProperty("attackers").EnumerateArray().ToList();
                if (atk.Count > 0) return (Array.Empty<int>(), new[] { new[] { b.GetProperty("i").GetInt32(), 0 } });
            }
            return (Array.Empty<int>(), Array.Empty<int[]>());
        }
        if (kind != nameof(PriorityActionRequest)) return null;
        int? Find(string action, string? def = null) => opts.Where(o => o.GetProperty("action").GetString() == action
            && (def == null || o.GetProperty("def").GetString() == def)
            && (action == "Pass" || o.GetProperty("payable").GetBoolean() || o.GetProperty("affordable").GetBoolean()))
            .Select(o => (int?)o.GetProperty("i").GetInt32()).FirstOrDefault();
        if (Find("PlayLand") is int land) return (new[] { land }, Array.Empty<int[]>());
        if (Find("CastSpell", Wrathful) is int cw) return (new[] { cw }, Array.Empty<int[]>());
        return Find("Pass") is int pass ? (new[] { pass }, Array.Empty<int[]>()) : null;
    }

    private static int? ControllerOf(JsonElement view, int oid) => view.GetProperty("battlefield").EnumerateArray()
        .Where(p => p.GetProperty("oid").GetInt32() == oid).Select(p => (int?)p.GetProperty("controller").GetInt32()).FirstOrDefault();

    private static int LifeOf(JsonElement view, int seat) => view.GetProperty("seats").EnumerateArray()
        .First(s => s.GetProperty("seat").GetInt32() == seat).GetProperty("life").GetInt32();

    internal static List<string> WrathfulOffered = new();

    private static void WrathfulOntoPlayer()
    {
        using var ui = new UiServerHandle(DragonBoard);
        ui.New("vrondiss", WrathfulSeed);
        int? chosenSeat = null, lifeAtChoice = null, damage = null;
        WrathfulOffered.Clear();
        for (int n = 0; n < 40000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            var view = root.GetProperty("view");
            Assert(root.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null,
                $"the game ended before the trigger resolved (answers {n}; offered [{string.Join(",", WrathfulOffered)}])");
            if (chosenSeat is int cs && LifeOf(view, cs) < lifeAtChoice)
            {
                damage = lifeAtChoice - LifeOf(view, cs);
                break;
            }
            var prompt = view.GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "nothing asked of the human seat");
            int rid = prompt.GetProperty("requestId").GetInt32();
            string kind = prompt.GetProperty("kind").GetString()!;
            if (chosenSeat == null && kind == nameof(AbilityTargetsRequest)
                && DefOf(view, prompt.GetProperty("source").GetProperty("oid").GetInt32()) == Wrathful)
            {
                int me = view.GetProperty("you").GetProperty("seat").GetInt32();
                int? pick = null;
                foreach (var o in prompt.GetProperty("options").EnumerateArray())
                {
                    var t = o.GetProperty("target");
                    if (t.GetProperty("type").GetString() == "Player")
                    {
                        int seat = t.GetProperty("seat").GetInt32();
                        WrathfulOffered.Add("player" + seat);
                        if (seat == 1) pick = o.GetProperty("i").GetInt32();
                    }
                    else if (t.TryGetProperty("oid", out var toid))
                    {
                        string? d = DefOf(view, toid.GetInt32());
                        Assert(!IsDragon(d), $"a Dragon is offered: {d}");
                        WrathfulOffered.Add($"{d ?? "?"}@{ControllerOf(view, toid.GetInt32())}");
                    }
                }
                Assert(WrathfulOffered.Count(x => x.StartsWith("player", StringComparison.Ordinal)) == 4, "all four players offered: " + string.Join(",", WrathfulOffered));
                Assert(WrathfulOffered.Any(x => x.StartsWith("player") && x != "player" + me), "an opponent is offered");
                Assert(pick != null, "seat 1 is offered");
                chosenSeat = 1;
                lifeAtChoice = LifeOf(view, 1);
                Assert(ui.Answer(rid, new[] { pick!.Value }), "the opponent chosen");
                continue;
            }
            if (kind == nameof(ManaSourcesRequest))
            {
                Assert(ui.Answer(rid, prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray()), "Tap for me accepted");
                continue;
            }
            if (WrathfulPick(view, prompt) is var (pk, pairs))
                Assert(ui.Answer(rid, pk, pairs), "scripted answer accepted: " + kind);
            else
            {
                var (fk, fpairs) = Prompts.FirstOption(prompt);
                Assert(ui.Answer(rid, fk, fpairs), "first option accepted: " + kind);
            }
        }
        Assert(damage is > 0, "seat 1 took damage from the trigger (offered " + string.Join(",", WrathfulOffered) + ")");
        Console.WriteLine($"  Wrathful Red Dragon's trigger offered [{string.Join(", ", WrathfulOffered)}]; chose player 1, who lost {damage} (seed {WrathfulSeed})");
        ui.PlayOut();
        using var end = JsonDocument.Parse(ui.State());
        Assert(end.RootElement.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays (P4)");
        Eq(end.RootElement.GetProperty("game").GetProperty("rejections").GetInt32(), 0, "rejections");
    }

    /// <summary>Counts the Wrathful trigger's requests that offer a player, and checks the answer is one of the options.</summary>
    private sealed class TriggerProbe : IAgent
    {
        private readonly IAgent _inner;
        private readonly HashSet<int> _dragons;
        public int PlayerOptionRequests, PlayerAnswers;
        public TriggerProbe(IAgent inner, HashSet<int> dragons) { _inner = inner; _dragons = dragons; }
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => _inner.Profile;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c)
        {
            var x = _inner.Decide(r, c);
            if (r is AbilityTargetsRequest t && t.Options.Any(o => o.Type == TargetType.Player))
            {
                PlayerOptionRequests++;
                var chosen = ((AbilityTargetsResponse)x).Targets;
                Assert(chosen.Length == 1 && t.Options.Any(o => o.Type == chosen[0].Type && o.Id == chosen[0].Id),
                    $"{_inner.Name} answered with a listed option");
                if (chosen[0].Type == TargetType.Player) PlayerAnswers++;
            }
            return x;
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    private static void WrathfulAgents()
    {
        var setup = DragonBoard(Runner.Prepare(DecksDir, new[] { "vrondiss", "dain", "frodo", "slow_samurai" }));
        var o = new RunOptions();
        foreach (var make in new Func<IAgent>[] { () => new RandomAgent(), () => new Random2Agent() })
        {
            int requests = 0, playerAnswers = 0, games = 0;
            string name = make().Name;
            for (ulong seed = 0; seed < 40 && (requests == 0 || playerAnswers == 0); seed++)
            {
                var probes = Enumerable.Range(0, 4).Select(_ => new TriggerProbe(make(), new())).ToArray();
                var g = Runner.PlayGame(setup, probes.Cast<IAgent>().ToArray(), seed, o, keepLog: false);
                games++;
                Assert(g.AgentError == null, $"{name} game {seed}: {g.AgentError}");
                Assert(g.ReplayOk, $"{name} game {seed} replays: {g.ReplayDifference}");
                requests += probes.Sum(p => p.PlayerOptionRequests);
                playerAnswers += probes.Sum(p => p.PlayerAnswers);
            }
            Assert(requests > 0, $"{name} met the trigger's request with a player option in {games} games");
            Console.WriteLine($"  {name}: {requests} trigger target requests with player options in {games} games, {playerAnswers} answered with a player");
        }
    }

    private const string Encyclopedia = "arcane_encyclopedia";

    /// <summary>Seat 0 (frodo) draws Plains and Arcane Encyclopedias; the other seats only basics.</summary>
    private static Runner.Setup EncyclopediaBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        decks[0] = WithLibrary(decks[0], Enumerable.Repeat("plains", 70).Concat(Enumerable.Repeat(Encyclopedia, 29)).ToList());
        for (int i = 1; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    private static int PoolTotal(JsonElement view)
    {
        var p = view.GetProperty("you").GetProperty("manaPool");
        return p.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number).Sum(x => x.Value.GetInt32());
    }

    /// <summary>
    /// PlayerApi 1.1.1 closes engine finding F3 (Play O-17): an untargeted activation submitted with an empty pool is
    /// paid while paying (a ManaSourcesRequest), not rejected. The page's dim "with mana already in your pool" entry is
    /// that submission; "tap mana for me" (the float-first plan) is unchanged and still offered.
    /// </summary>
    private static void EncyclopediaPaysWhileActivating()
    {
        using var ui = new UiServerHandle(EncyclopediaBoard);
        ui.New("frodo", 0);
        bool activated = false, asked = false;
        int libBefore = -1;
        for (int n = 0; n < 20000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            var view = root.GetProperty("view");
            Assert(root.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game ended before the activation");
            if (asked && view.GetProperty("you").GetProperty("librarySize").GetInt32() < libBefore) break;
            var prompt = view.GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "nothing asked of the human seat");
            int rid = prompt.GetProperty("requestId").GetInt32();
            string kind = prompt.GetProperty("kind").GetString()!;
            if (kind == nameof(ManaSourcesRequest))
            {
                if (activated && !asked && prompt.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object
                    && DefOf(view, src.GetProperty("oid").GetInt32()) == Encyclopedia) asked = true;
                Assert(ui.Answer(rid, prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray()), "Tap for me accepted");
                continue;
            }
            if (kind == nameof(PriorityActionRequest))
            {
                var opts = prompt.GetProperty("options").EnumerateArray().ToList();
                int? Find(string action, string def, Func<JsonElement, bool> ok) => opts.Where(o => o.GetProperty("action").GetString() == action
                    && o.GetProperty("def").GetString() == def && ok(o)).Select(o => (int?)o.GetProperty("i").GetInt32()).FirstOrDefault();
                var land = opts.FirstOrDefault(o => o.GetProperty("action").GetString() == "PlayLand");
                if (land.ValueKind == JsonValueKind.Object) { Assert(ui.Answer(rid, new[] { land.GetProperty("i").GetInt32() }), "land"); continue; }
                bool onField = Mine(view, Encyclopedia).Count > 0;
                if (!onField && Find("CastSpell", Encyclopedia, o => o.GetProperty("payable").GetBoolean() || o.GetProperty("affordable").GetBoolean()) is int cast)
                { Assert(ui.Answer(rid, new[] { cast }), "cast the Encyclopedia"); continue; }
                if (onField && !activated && PoolTotal(view) == 0
                    && Find("ActivateAbility", Encyclopedia, o => !o.GetProperty("payable").GetBoolean() && o.GetProperty("affordable").GetBoolean()) is int act)
                {
                    libBefore = view.GetProperty("you").GetProperty("librarySize").GetInt32();
                    activated = true;
                    Assert(ui.Answer(rid, new[] { act }), "the untargeted activation is accepted with an empty pool (1.1.1, F3)");
                    continue;
                }
            }
            var (pk, pairs) = Prompts.FirstOption(prompt);
            Assert(ui.Answer(rid, pk, pairs), "first option accepted: " + kind);
        }
        Assert(activated, "the Encyclopedia was activated with an empty pool");
        Assert(asked, "the engine asked a ManaSourcesRequest for the activation");
        Console.WriteLine("  Arcane Encyclopedia activated with an empty pool: ManaSourcesRequest asked, Tap for me paid it, a card drawn");
        ui.PlayOut();
        using var end = JsonDocument.Parse(ui.State());
        Assert(end.RootElement.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays (P4)");
        Eq(end.RootElement.GetProperty("game").GetProperty("rejections").GetInt32(), 0, "rejections");
    }
}
