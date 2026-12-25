using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play 0.3.0 (ruling PLAY-2026-12-23-p6-repin-0.3.52): one test per new request or choice.</summary>
public static partial class Program
{
    private static void P6Tests()
    {
        Test("P6 scry: bot v1 keeps a land below 5 lands and a nonland up to lands + 1, bottoms the rest, order kept (701.22a)", P6BotScry);
        Test("P6 scry: random agents split the cards, each once, both piles in library order", P6RandomScry);
        Test("P6 scry: the page shows the cards with a definition each, and the picked ones go to the bottom", P6PageScry);
        Test("P6 scry P2: in a game, only the scrying seat is sent the request", P6ScrySeat);
        Test("P6 attack cost: agents and page pay with the suggested sources; the page can pay the Phyrexian part with life", P6AttackCost);
        Test("P6 attack cost: an attack the engine calls unaffordable drops costed attackers, last first", P6Affordable);
        Test("P6 choose source and choose objects: agents answer legally, the page offers each as a click", P6Choose);
        Test("P6 target Min/Max: agents choose a count in range, the page states the range", P6MinMax);
        Test("P6 required blocks: agents give the suggested declaration, the page offers it", P6MustObey);
        Test("P6 Phyrexian mana on the page: pay with mana or with 2 life (107.4f)", P6Phyrexian);
        Test("P6 page: a sacrifice cost names the permanent, a discard says why, a second start finds the game, Quit stops it", P6PageRest);
        Test("P6 start failure: the error box shows with a console or with no stream, not when output is redirected", P6ErrorBox);
    }

    private static JsonElement P6Prompt(DecisionRequest r, PlayerView v)
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) Prompts.Write(w, r, v, new SortedSet<string>(StringComparer.Ordinal));
        return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
    }

    private static T P6Answer<T>(DecisionRequest r, int[] pick, int[][]? pairs = null) where T : DecisionResponse
    {
        var a = Prompts.Answer(r, r.RequestId, pick, pairs ?? Array.Empty<int[]>(), out var error);
        return a as T ?? throw new Exception(error ?? "wrong response type");
    }

    private static DecisionResponse P6Random(DecisionRequest r, ulong seed = 1) =>
        new RandomAgent().Decide(r, new AgentContext(0, new SplitMix64(seed), null!));

    private static (Board B, ScryRequest R) P6ScryBoard(int landsInHand, int landsOnBoard)
    {
        var b = new Board();
        for (int i = 0; i < landsInHand; i++) b.AddHand("plains");
        for (int i = 0; i < landsOnBoard; i++) b.Add("plains", 0);
        // A land, a mana value 2 card, a mana value 6 card.
        var r = new ScryRequest(1, 0, 1, 3, ImmutableArray.Create(901, 902, 903), "Scry 3")
        {
            CardDefinitions = ImmutableArray.Create("plains", "swiftfoot_boots", "samurai_enforcers"),
        };
        return (b, r);
    }

    private static void P6BotScry()
    {
        var (b, r) = P6ScryBoard(1, 2);
        var a = Ask<ScryResponse>(NewBot(), b, r);
        Assert(a.Top.SequenceEqual(new[] { 901, 902 }) && a.Bottom.SequenceEqual(new[] { 903 }), $"3 lands: top {string.Join(",", a.Top)}");
        var (b2, r2) = P6ScryBoard(2, 3);
        var a2 = Ask<ScryResponse>(NewBot(), b2, r2);
        Assert(a2.Top.SequenceEqual(new[] { 902 }) && a2.Bottom.SequenceEqual(new[] { 901, 903 }), $"5 lands: top {string.Join(",", a2.Top)}");
        var (b3, r3) = P6ScryBoard(0, 0);
        var a3 = Ask<ScryResponse>(NewBot(), b3, r3);
        Assert(a3.Top.SequenceEqual(new[] { 901 }), "no lands: a 2-drop is above lands + 1");
    }

    private static void P6RandomScry()
    {
        var r = new ScryRequest(1, 0, 1, 5, ImmutableArray.Create(1, 2, 3, 4, 5), "Scry 5");
        bool top = false, bottom = false;
        for (ulong seed = 0; seed < 20; seed++)
        {
            var a = (ScryResponse)P6Random(r, seed);
            Assert(a.Top.Concat(a.Bottom).OrderBy(x => x).SequenceEqual(r.Cards), "each card once");
            Assert(a.Top.SequenceEqual(a.Top.OrderBy(x => x)) && a.Bottom.SequenceEqual(a.Bottom.OrderBy(x => x)), "library order");
            top |= a.Top.Length > 0;
            bottom |= a.Bottom.Length > 0;
        }
        Assert(top && bottom, "both piles used");
    }

    private static void P6PageScry()
    {
        var (b, r) = P6ScryBoard(0, 0);
        var p = P6Prompt(r, b.View());
        Assert(p.GetProperty("mode").GetString() == "scry", "mode");
        Assert(p.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("def").GetString()).SequenceEqual(r.CardDefinitions), "defs");
        var a = P6Answer<ScryResponse>(r, new[] { 1 });
        Assert(a.Top.SequenceEqual(new[] { 901, 903 }) && a.Bottom.SequenceEqual(new[] { 902 }), "picked to the bottom");
    }

    private sealed class P6Watcher : IAgent
    {
        private readonly IAgent _inner = new Random2Agent();
        public Runner.Session? Session;
        public int Scries;
        public string? Leak;
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest request, AgentContext ctx)
        {
            if (request is ScryRequest)
            {
                Scries++;
                for (int s = 0; s < 4; s++)
                    if (s != ctx.Seat && Session!.SeatHandle(s).Pending() is not null) Leak = "seat " + s + " has a pending request";
            }
            return _inner.Decide(request, ctx);
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int attempt, AgentContext ctx) =>
            _inner.FollowUp(r, x, why, attempt, ctx);
    }

    private static void P6ScrySeat()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        for (int seed = 0; seed < 200; seed++)
        {
            var w = new P6Watcher[4];
            var agents = Enumerable.Range(0, 4).Select(i => (IAgent)(w[i] = new P6Watcher())).ToArray();
            var s = new Runner.Session(setup, agents, (ulong)seed, new RunOptions());
            foreach (var x in w) x.Session = s;
            s.Advance();
            if (w.Sum(x => x.Scries) == 0) continue;
            Assert(w.All(x => x.Leak == null), w.Select(x => x.Leak).FirstOrDefault(x => x != null) ?? "");
            Console.WriteLine($"  seed {seed}: {w.Sum(x => x.Scries)} scry request(s)");
            return;
        }
        throw new Exception("no seed in 0-199 met a scry");
    }

    private static readonly ManaPool P6Pool = new(0, 0, 0, 0, 0, 0, ImmutableArray<ManaPile>.Empty);

    private static AttackCostRequest P6Cost(ManaCost cost) => new(1, 0, ImmutableArray<AttackAssignment>.Empty, cost, P6Pool, 40,
        ImmutableArray.Create(new ManaSourceOption(5, PriorityActionType.ActivateManaAbility, 0, null, P6Pool)), ImmutableArray.Create(0));

    private static void P6AttackCost()
    {
        var r = P6Cost(new ManaCost(0, 0, 0, 0, 0, 0, 2));
        Assert(((AttackCostResponse)P6Random(r)).Sources.SequenceEqual(new[] { 0 }), "random: suggested");
        var b = new Board();
        Assert(Ask<AttackCostResponse>(NewBot(), b, r).Sources.SequenceEqual(new[] { 0 }), "bot: suggested");
        var p = P6Prompt(r, b.View());
        Assert(p.GetProperty("mode").GetString() == "sources" && !p.GetProperty("phyrexian").GetBoolean(), "page");
        Assert(P6Answer<AttackCostResponse>(r, new[] { 0 }).HybridAs == null, "no halves");
        var phy = P6Cost(new ManaCost(0, 0, 0, 0, 0, 0, 0, "{W/P}"));
        Assert(P6Answer<AttackCostResponse>(phy, Array.Empty<int>(), new[] { new[] { 1 } }).HybridAs!.Value.SequenceEqual(new[] { "P" }), "life");
    }

    private static void P6Affordable()
    {
        var two = ImmutableArray.Create(new ManaCost(0, 0, 0, 0, 0, 0, 2));
        var r = new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
            new AttackerOption(10, "a", ImmutableArray.Create(1)) { AttackCosts = two },
            new AttackerOption(11, "b", ImmutableArray.Create(1)),
            new AttackerOption(12, "c", ImmutableArray.Create(1)) { AttackCosts = two }));
        var all = ImmutableArray.Create(new AttackAssignment(10, 1), new AttackAssignment(11, 1), new AttackAssignment(12, 1));
        var one = AttackCosts.Affordable(r, all, a => a.Count(x => x.AttackerId != 11) <= 1);
        Assert(one.Select(x => x.AttackerId).SequenceEqual(new[] { 10, 11 }), "one tax paid");
        Assert(AttackCosts.Affordable(r, all, a => a.All(x => x.AttackerId == 11)).Single().AttackerId == 11, "none paid");
    }

    private static void P6Choose()
    {
        var b = new Board();
        var x = b.Add("plains", 0);
        var y = b.Add("swiftfoot_boots", 0);
        var src = new ChooseSourceRequest(1, 0, 1, 0, ImmutableArray.Create(x.ObjectId, y.ObjectId), "Choose a source");
        var objs = new ChooseObjectsRequest(2, 0, 1, 1, ImmutableArray.Create(x.ObjectId, y.ObjectId), "Return a land");
        Assert(src.Options.Contains(((ChooseSourceResponse)P6Random(src)).Chosen), "random source");
        Assert(((ChooseObjectsResponse)P6Random(objs)).Chosen.Length == 1, "random objects");
        Assert(src.Options.Contains(Ask<ChooseSourceResponse>(NewBot(), b, src).Chosen), "bot source");
        Assert(Ask<ChooseObjectsResponse>(NewBot(), b, objs).Chosen.Length == 1, "bot objects");
        foreach (var r in new DecisionRequest[] { src, objs })
        {
            var p = P6Prompt(r, b.View());
            Assert(p.GetProperty("mode").GetString() == "select" && p.GetProperty("max").GetInt32() == 1, "page");
            Assert(p.GetProperty("options")[1].GetProperty("def").GetString() == "swiftfoot_boots", "def");
        }
        Assert(P6Answer<ChooseSourceResponse>(src, new[] { 1 }).Chosen == y.ObjectId, "page source");
        Assert(P6Answer<ChooseObjectsResponse>(objs, new[] { 0 }).Chosen.Single() == x.ObjectId, "page objects");
    }

    private static void P6MinMax()
    {
        var b = new Board();
        var options = Enumerable.Range(0, 3).Select(_ => Opt(b.Add("devoted_retainer", 0))).ToImmutableArray();
        var r = new TargetSelectionRequest(1, 0, 1, "eerie_interlude", "Creature", options) { Min = 0, Max = 2 };
        for (ulong seed = 0; seed < 20; seed++)
        {
            var a = (TargetSelectionResponse)P6Random(r, seed);
            Assert(a.Targets.Length <= 2 && a.Targets.Distinct().Count() == a.Targets.Length, "random count");
        }
        var two = new TargetSelectionRequest(1, 0, 1, "eerie_interlude", "Creature", options) { Min = 2, Max = 3 };
        Assert(Ask<TargetSelectionResponse>(NewBot(), b, two).Targets.Length == 2, "bot takes the minimum");
        var p = P6Prompt(r, b.View());
        Assert(p.GetProperty("min").GetInt32() == 0 && p.GetProperty("max").GetInt32() == 2, "page range");
    }

    private static void P6MustObey()
    {
        var b = new Board();
        var mine = b.Add("devoted_retainer", 0);
        var block = ImmutableArray.Create(new BlockAssignment(mine.ObjectId, 700));
        var r = new DeclareBlockersRequest(1, 0, ImmutableArray<AttackerInfo>.Empty,
            ImmutableArray.Create(new BlockerOption(mine.ObjectId, "Retainer", ImmutableArray.Create(700))))
        { MustObey = 1, Suggested = block };
        Assert(((DeclareBlockersResponse)P6Random(r)).Assignments.SequenceEqual(block), "random");
        Assert(Ask<DeclareBlockersResponse>(NewBot(), b, r).Assignments.SequenceEqual(block), "bot");
        var p = P6Prompt(r, b.View());
        Assert(p.GetProperty("mustObey").GetInt32() == 1 && p.GetProperty("suggested")[0][0].GetInt32() == 0, "page");
    }

    private static void P6Phyrexian()
    {
        var r = new ManaPaymentRequest(1, 0, new ManaCost(0, 0, 0, 0, 0, 0, 1, "{W/P}"), P6Pool, 1, "norn_s_annex");
        var p = P6Prompt(r, new Board().View());
        Assert(p.GetProperty("options").GetArrayLength() == 3, "three ways");
        Assert(P6Answer<ManaPaymentResponse>(r, new[] { 0 }).HybridAs == null, "auto");
        Assert(P6Answer<ManaPaymentResponse>(r, new[] { 1 }).HybridAs!.Value.SequenceEqual(new[] { "W" }), "mana");
        Assert(P6Answer<ManaPaymentResponse>(r, new[] { 2 }).HybridAs!.Value.SequenceEqual(new[] { "P" }), "life");
    }

    private static void P6ErrorBox()
    {
        const uint unknown = 0, disk = 1, character = 2, pipe = 3;
        Assert(MtgPlay.Ui.Program.ShowErrorBox(false, character), "a console: box, as before");
        Assert(MtgPlay.Ui.Program.ShowErrorBox(true, unknown), "double-clicked, no stream: box");
        Assert(!MtgPlay.Ui.Program.ShowErrorBox(true, disk), "redirected to a file (START.bat): no box");
        Assert(!MtgPlay.Ui.Program.ShowErrorBox(true, pipe), "piped (CI): no box");
        Assert(!MtgPlay.Ui.Program.ShowErrorBox(true, character), "redirected to NUL: no box");
    }

    private static void P6PageRest()
    {
        var b = new Board();
        var land = b.Add("plains", 0);
        var cost = new AbilityCostChoiceRequest(1, 0, 1, 0, "sacrifice", 1,
            ImmutableArray.Create(ImmutableArray.Create(land.ObjectId)));
        Assert(P6Prompt(cost, b.View()).GetProperty("options")[0].GetProperty("cards")[0].GetProperty("def").GetString() == "plains", "sacrifice names it");
        var discard = new DiscardRequest(1, 0, 1, ImmutableArray<int>.Empty) { Reason = "Thrill of Possibility" };
        Assert(P6Prompt(discard, b.View()).GetProperty("reason").GetString() == "Thrill of Possibility", "reason");

        using var ui = new UiServerHandle(s => s);
        Assert(MtgPlay.Ui.OtherCopy.At(ui.Url).GetAwaiter().GetResult()?.Version == PlayVersion.Current, "the running game is recognised");
        using var http = new HttpClient();
        var quit = http.PostAsync(ui.Url + "/api/quit", new StringContent("{}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        Assert(quit.IsSuccessStatusCode, "quit answered");
        Assert(ui.Stopped(TimeSpan.FromSeconds(10)), "the server stopped");
    }
}
