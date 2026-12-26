using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play 0.10.0: the four finished decks (PlayerApi 1.33.0-1.36.0, engine 0.3.83), the finish check, and a
/// window lost without a goodbye.</summary>
public static partial class Program
{
    private static void FinishedDecksTests()
    {
        Test("finish check: every card of the four decks works but Mountain Stronghold and Cathedral of Serra", FinishCheck);
        Test("0.10.0 attack tax: bot-v1 pays none into a losing attack, and pays it for a free hit", TaxedLosingAttack);
        Test("0.10.0 prepared: every agent answers the copy's cast and its target; bot-v1 takes the best card", PreparedCopy);
        Test("0.10.0 Saga chapter I: every agent answers; bot-v1 exiles the biggest threat", SagaChapterOne);
        Test("0.10.0 real games: every agent plays through a prepared creature and Yojimbo's tax with no refusal", RealGamesMeetBoth);
        Test("ui 0.10.0: a window lost without a goodbye waits much longer during a game", LostWindowTicks);
        Test("ui 0.10.0: a game survives a lost window; a closed window still stops the program", LostWindowServer);
    }

    private static readonly string[] MayStayBasic = { "Mountain Stronghold", "Cathedral of Serra" };

    /// <summary>The deck cards that are still basic lands and are not allowed to be.</summary>
    private static List<string> StillBasic(string dir) => Directory.GetFiles(dir, "*.json").OrderBy(x => x, StringComparer.Ordinal)
        .SelectMany(f =>
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(f));
            return doc.RootElement.GetProperty("list").EnumerateArray()
                .Where(l => l.GetProperty("status").GetString() != "supported" && !MayStayBasic.Contains(l.GetProperty("name").GetString()))
                .Select(l => $"{l.GetProperty("name").GetString()} ({Path.GetFileName(f)})").ToList();
        }).ToList();

    private static void FinishCheck()
    {
        Eq(Directory.GetFiles(DecksDir, "*.json").Length, 4, "decks");
        var left = StillBasic(DecksDir);
        Assert(left.Count == 0, "still a basic land: " + string.Join(", ", left));
        // The check can fail: the same decks with one working card marked as not working.
        var tmp = Directory.CreateTempSubdirectory("finish-check").FullName;
        try
        {
            var deck = JsonNode.Parse(File.ReadAllText(Path.Combine(DecksDir, "frodo.json")))!;
            var row = deck["list"]!.AsArray().First(l => (string?)l!["status"] == "supported")!;
            row["status"] = "residue";
            File.WriteAllText(Path.Combine(tmp, "frodo.json"), deck.ToJsonString());
            Eq(string.Join(",", StillBasic(tmp)), $"{(string?)row["name"]} (frodo.json)", "the check names it");
        }
        finally { Directory.Delete(tmp, true); }
    }

    private static void TaxedLosingAttack()
    {
        var tax = ImmutableArray.Create(ManaCost.Parse("{2}"));
        foreach (bool blocked in new[] { true, false })
        {
            var b = new Board();
            var mine = b.Add("devoted_retainer", 0, power: 1, toughness: 1).ObjectId;
            if (blocked) b.Add("devoted_retainer", 1, power: 5, toughness: 5);
            var r = new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
                new AttackerOption(mine, "devoted_retainer", ImmutableArray.Create(1)) { AttackCosts = tax }));
            var a = Ask<DeclareAttackersResponse>(NewBot(), b, r, new StubPreview(b));
            Eq(a.Assignments.Length, blocked ? 0 : 1, blocked ? "a tax paid into a losing attack" : "a free hit not taken");
        }
    }

    private static void PreparedCopy()
    {
        const string copy = "lorehold_archivist::prepare";
        var b = new Board();
        b.Yard.Add(new CardView(901, "swiftfoot_boots"));
        b.Yard.Add(new CardView(902, "argentum_armor"));
        var cast = Act(PriorityActionType.CastSpell, 900, copy);
        var prio = Prio(b, cast);
        var bot = Ask<PriorityActionResponse>(NewBot(), b, prio);
        Assert(bot.Action == PriorityActionType.CastSpell && bot.CardObjectId == 900, $"bot: {bot.Action} {bot.CardObjectId}");
        var options = ImmutableArray.Create(new TargetOption(TargetType.Card, 901, "Swiftfoot Boots", null!),
            new TargetOption(TargetType.Card, 902, "Argentum Armor", null!));
        var target = new TargetSelectionRequest(2, 0, 900, copy, "card", options);
        for (ulong seed = 0; seed < 30; seed++)
            foreach (var a in EveryAgent(b, target, seed))
                Assert(((TargetSelectionResponse)a).Targets is [var t] && t.Type == TargetType.Card && t.Id is 901 or 902, "an offered card");
        var core = NewBot();
        Eq(Ask<TargetSelectionResponse>(core, b, target).Targets[0].Id, 902, "bot: the highest mana value card");
        Eq(core.Coverage.SpellTargetRequests, 0, "not counted as a card without a role");
    }

    private static void SagaChapterOne()
    {
        var b = new Board();
        var saga = b.Add("summon_yojimbo", 0);
        var plate = b.Add("darksteel_plate", 1);
        var threat = b.Add("devoted_retainer", 1, power: 6, toughness: 6, tapped: true);
        var r = new AbilityTargetsRequest(1, 0, saga.ObjectId, -1, "", ImmutableArray.Create(Opt(plate), Opt(threat)), 3);
        for (ulong seed = 0; seed < 30; seed++)
            foreach (var a in EveryAgent(b, r, seed))
                Assert(((AbilityTargetsResponse)a).Targets is [var t] && (t.Id == plate.ObjectId || t.Id == threat.ObjectId), "an offered target");
        Eq(Ask<AbilityTargetsResponse>(NewBot(), b, r).Targets[0].Id, threat.ObjectId, "bot: the biggest threat");
    }

    /// <summary>Real games on the pinned engine with libraries stacked so that both cards come up: every seat holds
    /// lands, Summon: Yojimbo or Lorehold Archivist, and big creatures that fill the graveyard at cleanup.</summary>
    private static Runner.Setup FinishedBoard(Runner.Setup s)
    {
        var decks = s.SeatDecks.ToList();
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        List<string> Rigged(Deck d, string card, params string[] more)
        {
            var lands = d.Library.Where(basics.Contains).ToList();
            return Enumerable.Range(0, 45).Select(k => lands[k % lands.Count])
                .Concat(Enumerable.Repeat(card, 30))
                .Concat(Enumerable.Range(0, 24).Select(k => more[k % more.Length])).ToList();
        }
        decks[0] = WithLibrary(decks[0], Rigged(decks[0], "lorehold_archivist", "argentum_armor", "swiftfoot_boots"));
        decks[2] = WithLibrary(decks[2], Rigged(decks[2], "summon_yojimbo", "devoted_retainer"));
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    private static void RealGamesMeetBoth()
    {
        var setup = FinishedBoard(Runner.Prepare(DecksDir, Decks.DefaultSeats));
        foreach (var agent in new[] { BotV1Agent.AgentName, RandomAgent.AgentName, Random2Agent.AgentName })
        {
            var met = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var o = new RunOptions { Agents = Enumerable.Repeat(agent, 4).ToArray() };
            for (ulong seed = 0; seed < 12; seed++)
            {
                var g = Runner.PlayGame(setup, Runner.AgentsFor(o, 4, seed), seed, o, keepLog: true);
                Assert(g.AgentError == null && g.ReplayOk && g.Rejections.All(x => x == 0),
                    $"{agent} seed {seed}: {g.AgentError ?? g.ReplayDifference} rejections {string.Join(",", g.Rejections)}");
                foreach (var e in g.Log!)
                {
                    var name = e.GetType().Name;
                    if (name is "PreparedEvent" or "UnpreparedEvent" or "AttackTaxedEvent") met[name] = met.GetValueOrDefault(name) + 1;
                }
            }
            Console.WriteLine($"    {agent}: " + string.Join(", ", met.Select(x => $"{x.Key} {x.Value}")));
            Assert(met.ContainsKey("PreparedEvent") && met.ContainsKey("AttackTaxedEvent"), $"{agent}: a card never came up");
        }
    }

    private static void LostWindowTicks()
    {
        var p = new Presence();
        p.Opened("a");
        p.Closed("a");
        for (int i = 0; i < 9; i++) Assert(!p.Tick(3, 10, true), "lost during a game: the long limit");
        Assert(p.Tick(3, 10, true), "and then it stops");
        // Without a game the short limit; a goodbye before or after the stream ends means closed.
        p.Opened("b");
        p.Closed("b");
        Assert(!p.Tick(3, 10, false) && !p.Tick(3, 10, false) && p.Tick(3, 10, false), "no game: the short limit");
        p.Opened("c");
        p.Goodbye("c");
        p.Closed("c");
        Assert(!p.Tick(3, 10, true) && !p.Tick(3, 10, true) && p.Tick(3, 10, true), "goodbye first");
        p.Opened("d");
        p.Closed("d");
        p.Goodbye("d");
        Assert(!p.Tick(3, 10, true) && !p.Tick(3, 10, true) && p.Tick(3, 10, true), "goodbye after");
        // A new window replaces the lost ones.
        p.Opened("e");
        p.Closed("e");
        p.Opened("f");
        p.Goodbye("f");
        p.Closed("f");
        Assert(!p.Tick(3, 10, true) && !p.Tick(3, 10, true) && p.Tick(3, 10, true), "lost window replaced");
    }

    private static void LostWindowServer()
    {
        using var ui = new Ui(UiOpts() with { StopAfterSeconds = 3, StopLostAfterSeconds = 600 });
        ui.Post("/api/new", new { deck = "dain", seed = 1 });
        IDisposable Window(string id)
        {
            var r = ui.Http.GetAsync("/api/presence?window=" + id, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            var s = r.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
            Assert(s.Read(new byte[64]) > 0, "the stream answers");
            return r;
        }
        var stopped = ui.Server.WaitForShutdownAsync();
        Window("lost").Dispose();
        Assert(!stopped.Wait(TimeSpan.FromSeconds(8)), "a game in progress outlives a lost window");
        var closed = Window("closed");
        ui.Post("/api/goodbye", new { window = "closed" });
        closed.Dispose();
        Assert(stopped.Wait(TimeSpan.FromSeconds(30)), "stopped after the window said goodbye");
    }
}
