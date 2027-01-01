using System.Diagnostics;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>"Resolve all" (ruling PLAY-2027-01-01-resolve-all): the stops, only Pass is sent, replay, 1,000 triggers.</summary>
public static partial class Program
{
    private static void ResolveTests()
    {
        Test("resolve all: a number stops there, then all of the rest; only Pass is sent; the report replays", ResolveNumber);
        Test("resolve all: stops at a new different trigger", ResolveNewTrigger);
        Test("resolve all: stops at a choice and never answers it", ResolveChoice);
        Test("resolve all: stops at a response", ResolveResponse);
        Test("resolve all: Always starts by itself and can be turned off", ResolveAlways);
        Test("resolve all: 1,000 identical triggers, four seats", ResolveThousand);
        Test("resolve all: Stop takes the first press, held by the mouse or Enter, in a browser", ResolveStopPress);
    }

    private const string Life = """{"node": "gainLife", "target": {"controller": "you", "of": "player"}, "amount": 1}""";

    private static string TestCard(string id, int n, string type, string text, string body) =>
        $$"""{"id": "{{id}}", "oracleId": "00000000-0000-0000-0000-{{n:D12}}", "name": "{{id}}", "manaCost": "{0}", "types": ["{{type}}"], "colorIdentity": [], "text": "{{text}}", """ + body + "}";

    private static string Watcher(string id, int n, string trigger, string effects) =>
        TestCard(id, n, "Enchantment", "Watches.", $$"""
            "abilities": [{"kind": "triggered", "trigger": {{trigger}}, "effects": [{{effects}}]}]
            """);

    private static string Warden(string effects = Life) => Watcher("test_warden", 2,
        """{"on": "entersBattlefield", "source": {"of": "permanent", "controller": "you", "types": ["Creature"]}}""", effects);

    private static string Dawn() => Watcher("test_dawn", 3, """{"on": "gainsLife", "source": {"controller": "you", "of": "any"}}""",
        """{"node": "pay", "mana": "{2}", "optional": true}, {"node": "draw", "target": {"controller": "you", "of": "player"}, "count": 1, "ifYouDid": true}""");

    private static string Army(int count) => TestCard("test_muster", 1, "Sorcery", "Create Soldiers.", $$$"""
        "spell": {"targets": "none", "effects": [{"node": "createToken", "name": "Soldier", "power": 1, "toughness": 1,
          "types": ["Creature"], "subtypes": ["Soldier"], "colors": ["W"], "count": {{{count}}}, "target": {"controller": "you", "of": "player"}}]}
        """);

    private static readonly string Poke = TestCard("test_poke", 4, "Instant", "Destroy target creature.",
        "\"spell\": {\"targets\": \"targetCreature\", \"effects\": [{\"node\": \"destroy\", \"target\": {\"of\": \"permanent\", \"types\": [\"Creature\"], \"mode\": \"target\"}}]}");

    /// <summary>Seat 0: plains and the test cards in turn. The others: basic lands, or nothing but a free instant.</summary>
    private static Func<Runner.Setup, Runner.Setup> ResolveBoard(bool pokes, params string[] cards) => s =>
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var ids = cards.Select(c => JsonDocument.Parse(c).RootElement.GetProperty("id").GetString()!).ToList();
        var decks = s.SeatDecks.ToList();
        for (int i = 0; i < decks.Count; i++)
        {
            var d = decks[i];
            var extra = i == 0 ? cards : pokes ? new[] { Poke } : Array.Empty<string>();
            var lands = d.Library.Where(basics.Contains).ToList();
            var library = i == 0 ? Enumerable.Range(0, 99).Select(k => k % (ids.Count + 1) == 0 ? "plains" : ids[k % (ids.Count + 1) - 1]).ToList()
                : Enumerable.Range(0, 99).Select(k => pokes ? "test_poke" : lands[k % lands.Count]).ToList();
            string json = extra.Length == 0 ? d.CardsJson : d.CardsJson.TrimEnd()[..^1] + "," + string.Join(",", extra) + "]";
            decks[i] = new Deck
            {
                Name = d.Name, Sha256 = d.Sha256, CommanderName = d.CommanderName, CommanderId = d.CommanderId, ColorIdentity = d.ColorIdentity,
                Library = library, StandIns = d.StandIns,
                Cards = DslLoader.LoadFromJson("{\"schemaVersion\":" + JsonSerializer.Serialize(d.Dsl) + ",\"cards\":" + json + "}"),
                CardsJson = json, Dsl = d.Dsl,
            };
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = Decks.Merge(decks) };
    };

    private static JsonElement Now(Ui ui)
    {
        using var doc = JsonDocument.Parse(ui.State());
        return doc.RootElement.Clone();
    }

    private static JsonElement? Part(JsonElement state, string name) =>
        state.TryGetProperty("view", out var v) && v.TryGetProperty(name, out var x) ? x
        : state.TryGetProperty(name, out var y) ? y : null;

    /// <summary>Casts the named cards in order, then the army, and stops when its run is on the stack.</summary>
    private static JsonElement ToRun(Ui ui, string[] first, int count, string opponents = "bot-v1")
    {
        Assert(ui.Post("/api/new", new { deck = "frodo", seed = 0, opponents }).GetProperty("ok").GetBoolean(), "started");
        var want = new Queue<string>(first.Append("test_muster"));
        var seen = new List<string>();
        for (int n = 0; n < 600; n++)
        {
            var state = Now(ui);
            if (Part(state, "run") is { } run && run.GetProperty("def").GetString() == "test_warden" && run.GetProperty("count").GetInt32() == count) return state;
            var prompt = state.GetProperty("view").GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "a question for you: " + string.Join(" ", seen.TakeLast(8)));
            string kind = prompt.GetProperty("kind").GetString()!;
            if (kind != nameof(PriorityActionRequest)) { seen.Add(kind); ClickFirst(ui, prompt); continue; }
            var opts = prompt.GetProperty("options").EnumerateArray().ToList();
            JsonElement? Find(string action, string? def) => opts.Where(o => o.GetProperty("action").GetString() == action
                    && (def == null || (o.TryGetProperty("def", out var d) && d.GetString() == def)))
                .Select(o => (JsonElement?)o).FirstOrDefault();
            var act = (want.Count > 0 ? Find("CastSpell", want.Peek()) : null) ?? Find("PlayLand", null);
            if (act is { } a && a.GetProperty("action").GetString() == "CastSpell") seen.Add("cast " + want.Dequeue());
            act ??= Find("Pass", null);
            Assert(ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = new[] { act!.Value.GetProperty("i").GetInt32() } })
                .GetProperty("ok").GetBoolean(), "answered");
        }
        throw new Exception("no run: " + string.Join(" ", seen.TakeLast(20)));
    }

    private static int RequestOf(JsonElement state) => state.GetProperty("view").GetProperty("prompt").GetProperty("requestId").GetInt32();

    /// <summary>Starts a resolve and goes on as the page does until it stops; the state at the stop.</summary>
    private static JsonElement Resolve(Ui ui, JsonElement state, int count, bool always = false)
    {
        var res = ui.Post("/api/resolve", new { requestId = RequestOf(state), count, always });
        Assert(res.GetProperty("ok").GetBoolean(), "resolve taken: " + res);
        for (int n = 0; n < 100000; n++)
        {
            var now = Now(ui);
            if (Part(now, "resolving") == null) return now;
            Assert(ui.Post("/api/resolve", new { }).GetProperty("ok").GetBoolean(), "goes on");
        }
        throw new Exception("still resolving");
    }

    private static (string Why, int Done) StoppedAt(JsonElement state)
    {
        var s = Part(state, "stopped") ?? throw new Exception("nothing says why it stopped: " + state);
        return (s.GetProperty("why").GetString()!, s.GetProperty("done").GetInt32());
    }

    private static int Decisions(Ui ui) => ui.Server.Game!.Engine.Log.OfType<DecisionLoggedEvent>().Count();

    /// <summary>Every answer this seat gave since <paramref name="from"/> is a pass.</summary>
    private static int OnlyPasses(Ui ui, int from)
    {
        var mine = ui.Server.Game!.Engine.Log.OfType<DecisionLoggedEvent>().Skip(from).Where(e => e.Request.PlayerIndex == 0).ToList();
        foreach (var e in mine)
            Assert(e.Response is PriorityActionResponse r && r.Action == PriorityActionType.Pass, "only Pass is sent: " + e.Response);
        return mine.Count;
    }

    private static void ResolveNumber()
    {
        var o = UiOpts(transform: ResolveBoard(false, Warden(), Army(12))) with { ReportDir = Path.Combine(Root, "out", "resolve-reports") };
        using var ui = new Ui(o);
        var state = ToRun(ui, new[] { "test_warden" }, 12);
        var run = Part(state, "run")!.Value;
        var life = run.GetProperty("all").GetProperty("players")[0].GetProperty("life");
        Eq(life[1].GetInt32() - life[0].GetInt32(), 12, "the end result");
        var each = run.GetProperty("each").GetProperty("players")[0].GetProperty("life");
        Eq(each[1].GetInt32() - each[0].GetInt32(), 1, "each one");
        Assert(run.GetProperty("all").GetProperty("complete").GetBoolean(), "complete");
        var stale = ui.Post("/api/resolve", new { requestId = -5, count = 3 });
        Assert(!stale.GetProperty("ok").GetBoolean(), "a stale question resolves nothing");
        int from = Decisions(ui);
        state = Resolve(ui, state, 5);
        Eq(StoppedAt(state), ("done", 5), "the number asked for");
        Eq(OnlyPasses(ui, from), 5, "one pass each");
        Eq(Part(state, "run")!.Value.GetProperty("count").GetInt32(), 7, "the rest still wait");
        from = Decisions(ui);
        state = Resolve(ui, state, 7);
        Eq(StoppedAt(state), ("done", 7), "the end of the run");
        Eq(OnlyPasses(ui, from), 7, "one pass each");
        Assert(Part(state, "run") == null, "no run left");
        var report = ui.Post("/api/report", new { });
        string text = File.ReadAllText(Path.Combine(o.ReportDir!, report.GetProperty("file").GetString()!));
        var (again, error) = new UiServer(o with { ReportDir = null }).Replay(text);
        Assert(error == null, "replays: " + error);
        Eq(again!.Replace("\r", ""), text.Replace("\r", ""), "the replay reads the same");
        Assert(ui.Post("/api/concede", new { }).GetProperty("ok").GetBoolean(), "concede");
        Assert(Now(ui).GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the log replays");
    }

    private static void ResolveNewTrigger()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Warden(), Dawn(), Army(8))));
        var state = ToRun(ui, new[] { "test_dawn", "test_warden" }, 8);
        int from = Decisions(ui);
        state = Resolve(ui, state, 8);
        Eq(StoppedAt(state), ("new", 1), "the other trigger stops it");
        Eq(Part(state, "stopped")!.Value.GetProperty("newDef").GetString(), "test_dawn", "named");
        OnlyPasses(ui, from);
    }

    private static void ResolveChoice()
    {
        var scry = Life + """, {"node": "scry", "target": {"controller": "you", "of": "player"}, "count": 1}""";
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Warden(scry), Army(8))));
        var state = ToRun(ui, new[] { "test_warden" }, 8);
        int from = Decisions(ui);
        state = Resolve(ui, state, 8);
        Eq(StoppedAt(state).Why, "choice", "a question stops it");
        var prompt = state.GetProperty("view").GetProperty("prompt");
        Assert(prompt.GetProperty("kind").GetString() != nameof(PriorityActionRequest), "the question is still open: " + prompt);
        OnlyPasses(ui, from);
    }

    private static void ResolveResponse()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(true, Warden(), Army(60))));
        var state = ToRun(ui, new[] { "test_warden" }, 60, "random-2");
        int from = Decisions(ui);
        state = Resolve(ui, state, 60);
        var (why, done) = StoppedAt(state);
        Eq(why, "new", "the response stops it");
        Eq(Part(state, "stopped")!.Value.GetProperty("newDef").GetString(), "test_poke", "named");
        Assert(done < 60, "not all resolved");
        OnlyPasses(ui, from);
    }

    private static void ResolveAlways()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Warden(), Army(6))));
        var state = ToRun(ui, new[] { "test_warden" }, 6);
        Assert(!Part(state, "run")!.Value.GetProperty("always").GetBoolean(), "off at first");
        state = Resolve(ui, state, 2, always: true);
        Assert(Part(state, "run")!.Value.GetProperty("always").GetBoolean(), "on");
        ui.Post("/api/always", new { def = "test_warden", on = false });
        Assert(!Part(Now(ui), "run")!.Value.GetProperty("always").GetBoolean(), "off again");
    }

    private static void ResolveThousand()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Warden(), Army(1000))));
        var state = ToRun(ui, new[] { "test_warden" }, 1000);
        var run = Part(state, "run")!.Value;
        var life = run.GetProperty("all").GetProperty("players")[0].GetProperty("life");
        Eq(life[1].GetInt32() - life[0].GetInt32(), 1000, "the end result");
        var watch = Stopwatch.StartNew();
        ui.State();
        double show = watch.Elapsed.TotalSeconds;
        int from = Decisions(ui);
        watch.Restart();
        state = Resolve(ui, state, 1000);
        double took = watch.Elapsed.TotalSeconds;
        Eq(StoppedAt(state), ("done", 1000), "all of them");
        Eq(OnlyPasses(ui, from), 1000, "one pass each");
        Console.WriteLine($"    1,000 triggers: the state with the pop-up {show:0.00} s, Resolve all {took:0.0} s");
    }

    private static void ResolveStopPress()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Warden(), Army(1000))));
        ToRun(ui, new[] { "test_warden" }, 1000);
        var script = Path.Combine(Directory.GetParent(DecksDir)!.FullName, "tools", "verify", "stop.mjs");
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(ui.Server.Url);
        using var node = Process.Start(start)!;
        var errors = node.StandardError.ReadToEndAsync();
        var said = node.StandardOutput.ReadToEndAsync();
        if (!node.WaitForExit(120_000)) { node.Kill(true); throw new Exception("stop.mjs did not finish"); }
        Assert(node.ExitCode == 0, said.Result + errors.Result);
    }
}
