using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Screen B (ruling PLAY-2026-12-31-screen-b-crowds): crowded boards and your hand. The page's own part (piles,
/// hand order, skipping) is checked in tools/verify/screen.mjs.</summary>
public static partial class Program
{
    private static void ScreenBTests()
    {
        Test("screen B: Skip stops when you or yours is targeted, and at an opponent's untargeted stack item; nothing else", SkipStopReasons);
        Test("screen B: no card name or text the page shows holds '@' (0.3.88)", NoAtInCardText);
        Test("screen B: a refused attack with a must-attack-together group: the bots send the engine's Suggested (R-13)", SuggestedAfterRefusal);
        Test("screen B: refused new targets of a copy: the bots keep the old ones, once", KeepCopyTargets);
        Test("screen B: 1,000 tokens through the engine: all attack in one answer; time to declare and to act again", ThousandTokens);
    }

    private static void SkipStopReasons()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var v = ui.Server.Game!.SeatHandle(0).View();
        var pass = new PriorityActionRequest(1, 0, TurnStep.Main1, true,
            ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0)));
        PermanentView Perm(int oid, int controller) => new(oid, "plains", controller, controller, false, false, 0, false, 0, null, null,
            ImmutableArray<int>.Empty, ImmutableArray.Create("Land"), ImmutableArray<string>.Empty, ImmutableArray<string>.Empty,
            null, null, ImmutableArray<string>.Empty, null, null, null, ImmutableArray<int>.Empty);
        StackItemView Item(int id, int controller, params Target[] targets) =>
            new(id, StackItemKind.Spell, "plains", controller, null, targets.ToImmutableArray(), false, false, null);
        string? Stop(params StackItemView[] stack) => Prompts.SkipStop(pass, v with
        {
            Battlefield = ImmutableArray.Create(Perm(500, 0), Perm(501, 1)),
            Stack = stack.ToImmutableArray(),
        });
        const string Targeted = "you or something of yours is targeted", Untargeted = "an opponent has something on the stack with no target";

        Eq(Stop(), null, "empty stack");
        Eq(Stop(Item(700, 1, new Target(TargetType.Player, 0))), Targeted, "you are targeted");
        Eq(Stop(Item(700, 1, new Target(TargetType.Permanent, 500))), Targeted, "your permanent is targeted");
        Eq(Stop(Item(700, 0), Item(701, 1, new Target(TargetType.StackItem, 700))), Targeted, "your spell is targeted");
        Eq(Stop(Item(700, 1)), Untargeted, "an opponent's untargeted item");
        Eq(Stop(Item(700, 0)), null, "your own untargeted item");
        Eq(Stop(Item(700, 1, new Target(TargetType.Permanent, 501))), null, "an opponent targets their own");
        Eq(Stop(Item(700, 1, new Target(TargetType.Player, 2))), null, "another player is targeted");
    }

    private static void NoAtInCardText()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var seat = ui.Server.Game!.SeatHandle(0);
        int read = 0;
        foreach (var file in Directory.GetFiles(DecksDir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var c in doc.RootElement.GetProperty("cards").EnumerateArray())
            {
                if (seat.CardFacts(c.GetProperty("id").GetString()!) is not CardFactsView f) continue;
                read++;
                Assert(!f.Name.Contains('@') && !(f.Text ?? "").Contains('@'), f.Name + ": " + f.Text);
            }
        }
        Assert(read > 100, "cards read: " + read);
    }

    private static void SuggestedAfterRefusal()
    {
        var suggested = ImmutableArray.Create(new AttackAssignment(11, 1));
        var req = new DeclareAttackersRequest(7, 0, ImmutableArray<AttackerOption>.Empty) with
        {
            MustAttackTogether = new AttackersNeeded(1, ImmutableArray<int>.Empty),
            Suggested = suggested,
        };
        var refused = new DeclareAttackersResponse(7, 0, ImmutableArray<AttackAssignment>.Empty);
        foreach (var agent in new IAgent[] { new RandomAgent(), new BotV1Agent(BotProfile.Default) })
        {
            var ctx = NewProbe(3).Ctx;
            var next = agent.FollowUp(req, refused, "refused", 1, ctx) as DeclareAttackersResponse;
            Assert(next != null && next.Assignments.SequenceEqual(suggested), agent.GetType().Name + " sends Suggested");
            Assert(agent.FollowUp(req, refused, "refused", 2, ctx) is null, agent.GetType().Name + " sends it once");
            Assert(agent.FollowUp(req with { MustAttackTogether = null }, refused, "refused", 1, ctx) is null,
                agent.GetType().Name + " leaves other refusals recorded");
        }
    }

    private static void KeepCopyTargets()
    {
        var req = new ChooseCopyTargetsRequest(7, 0, 3, "plains", ImmutableArray<TargetOption>.Empty);
        var picked = new ChooseCopyTargetsResponse(7, 0, ImmutableArray.Create(new Target(TargetType.Player, 1)));
        var kept = new ChooseCopyTargetsResponse(7, 0, ImmutableArray<Target>.Empty);
        foreach (var agent in new IAgent[] { new RandomAgent(), new Random2Agent(), new BotV1Agent(BotProfile.Default) })
        {
            var ctx = NewProbe(3).Ctx;
            var next = agent.FollowUp(req, picked, "refused", 1, ctx) as ChooseCopyTargetsResponse;
            Assert(next is { Targets.IsEmpty: true }, agent.GetType().Name + " keeps the old targets");
            Assert(agent.FollowUp(req, kept, "refused", 1, ctx) is null, agent.GetType().Name + " leaves a refused keep recorded");
            Assert(agent.FollowUp(req, picked, "refused", 2, ctx) is null, agent.GetType().Name + " sends it once");
        }
    }

    // A test-only card: {0}, a thousand hasty 1/1 Soldiers.
    private const string Muster = """
        {"id": "test_muster", "oracleId": "00000000-0000-0000-0000-000000000001", "name": "Test Muster", "manaCost": "{0}",
         "types": ["Sorcery"], "colorIdentity": [], "text": "Create a thousand Soldiers.",
         "spell": {"targets": "none", "effects": [{"node": "createToken", "name": "Soldier", "power": 1, "toughness": 1,
           "types": ["Creature"], "subtypes": ["Soldier"], "colors": ["W"], "keywords": ["haste"], "count": 1000,
           "target": {"controller": "you", "of": "player"}}]}}
        """;

    private static Runner.Setup MusterBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        var d = decks[0];
        // The other cards' text stays as it is: a card shared between decks must be byte-identical.
        string json = d.CardsJson.TrimEnd()[..^1] + "," + Muster + "]";
        decks[0] = new Deck
        {
            Name = d.Name, Sha256 = d.Sha256, CommanderName = d.CommanderName, CommanderId = d.CommanderId, ColorIdentity = d.ColorIdentity,
            Library = Enumerable.Range(0, 99).Select(k => k % 3 == 0 ? "plains" : "test_muster").ToList(), StandIns = d.StandIns,
            Cards = DslLoader.LoadFromJson("{\"schemaVersion\":" + JsonSerializer.Serialize(d.Dsl) + ",\"cards\":" + json + "}"),
            CardsJson = json, Dsl = d.Dsl,
        };
        for (int i = 1; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = Decks.Merge(decks) };
    }

    private static void ThousandTokens()
    {
        using var ui = new Ui(UiOpts(transform: MusterBoard));
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        bool cast = false;
        double declare = -1, after = -1;
        for (int n = 0; n < 400 && after < 0; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var view = doc.RootElement.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "a question for you");
            string kind = prompt.GetProperty("kind").GetString()!;
            int id = prompt.GetProperty("requestId").GetInt32();
            if (kind == nameof(PriorityActionRequest))
            {
                var opts = prompt.GetProperty("options").EnumerateArray().ToList();
                JsonElement? Find(string action) => opts.Where(o => o.GetProperty("action").GetString() == action)
                    .Select(o => (JsonElement?)o).FirstOrDefault();
                var act = (cast ? null : Find("CastSpell")) ?? Find("PlayLand") ?? Find("Pass");
                if (act!.Value.GetProperty("action").GetString() == "CastSpell") cast = true;
                Assert(ui.Post("/api/answer", new { requestId = id, pick = new[] { act.Value.GetProperty("i").GetInt32() } }).GetProperty("ok").GetBoolean(), "answered");
                continue;
            }
            if (kind == nameof(DeclareAttackersRequest))
            {
                var options = prompt.GetProperty("options").EnumerateArray().ToList();
                Eq(options.Count, 1000, "every token can attack");
                var pairs = options.Select(o => new[] { o.GetProperty("i").GetInt32(), 0 }).ToArray();
                var watch = Stopwatch.StartNew();
                var res = ui.Post("/api/answer", new { requestId = id, pick = Array.Empty<int>(), pairs });
                Assert(res.GetProperty("ok").GetBoolean(), "the attack is accepted: " + res);
                ui.State();
                declare = watch.Elapsed.TotalSeconds;
                using var next = JsonDocument.Parse(ui.State());
                var q = next.RootElement.GetProperty("view").GetProperty("prompt");
                Assert(q.ValueKind == JsonValueKind.Object, "a next question");
                watch.Restart();
                ClickFirst(ui, q);
                ui.State();
                after = watch.Elapsed.TotalSeconds;
                continue;
            }
            ClickFirst(ui, prompt);
        }
        Assert(after >= 0, "reached the attack");
        Console.WriteLine($"    1,000 tokens: declare the attack {declare:0.00} s, the next action {after:0.00} s (engine and page together)");
    }
}
