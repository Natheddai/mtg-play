using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// Play 0.1.12 (ruling PLAY-2026-12-12-repin-0.3.39 §6, part B; engine 0.3.40, PlayerApi 1.4.0; review
/// ENGINE-2026-12-12-a1ce72f "For Play part B"): the Treasure as a planned source, the refusal of an unpayable start or
/// target, and Back (CancelResponse) on every cancelable prompt. One test per §6 item.
/// </summary>
public static partial class Program
{
    public const string TreasurePageFile = "out/treasure-page.jsonl";

    private static void TreasureTests()
    {
        Test("§6.1 Back: every prompt the engine marks cancelable shows Back and sends a CancelResponse; other prompts refuse it (never sent to the engine)", BackShape);
        Test("§6.1 Back, live: Back at every cancelable prompt the decks reach returns the same priority with nothing changed; the cancels are in the log and the game replays", BackEverywhere);
        Test("§6.2 sources: a source used by sacrificing it reads \"Sacrifice Treasure: add {W}\"; \"Tap for me\" stays the engine's suggestion", SacrificeLabel);
        Test("§6.3 refused start: pressing a dimmed action sends it; the engine's message is shown as it is and the page stays at the same priority (no Start anyway step)", RefusedDimmedCast);
        Test("§6.4 refused target: random-1 and random-2 try the other targets in random order (no-ward first), then cancel; not cancelable: no follow-up (P5); ward preferred on the first pick", RefusedTargetAgents);
        Test("§6.4 refused target, runner: retries and cancels are counted per seat for the run summary, never as rejections or in the record", RefusedTargetRunner);
        Test("§6.5 acceptance: frodo seed 0, a land and a Treasure pay for a 2-mana spell by the engine's plan; the Treasure is sacrificed, the game finishes and replays (P3 file, P4)", TreasurePageGame);
    }

    // ---------------------------------------------------------------- shared

    private static JsonElement StateOf(Ui ui)
    {
        using var doc = JsonDocument.Parse(ui.State());
        return doc.RootElement.Clone();
    }

    /// <summary>The view without the prompt's request id (the one thing a fresh priority request changes).</summary>
    private static string ViewSansRequest(JsonElement state)
    {
        var view = state.GetProperty("view");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var p in view.EnumerateObject())
            {
                if (p.Name != "prompt") { p.WriteTo(w); continue; }
                w.WritePropertyName("prompt");
                w.WriteStartObject();
                foreach (var q in p.Value.EnumerateObject()) if (q.Name != "requestId") q.WriteTo(w);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string Kind(JsonElement prompt) => prompt.GetProperty("kind").GetString()!;
    private static int Rid(JsonElement prompt) => prompt.GetProperty("requestId").GetInt32();
    private static bool Flag(JsonElement o, string f) => o.TryGetProperty(f, out var x) && x.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The clicker for the live §6 tests: Bold (plays a land, casts what it can by the engine's plan, attacks), and
    /// otherwise activates an affordable non-mana ability (an equip), so activations reach their prompts too.
    /// </summary>
    private static (int[], int[][]) Driver(JsonElement prompt, JsonElement view)
    {
        if (Kind(prompt) == nameof(PriorityActionRequest))
        {
            var opts = prompt.GetProperty("options").EnumerateArray().ToList();
            bool canLand = opts.Any(o => o.GetProperty("action").GetString() == "PlayLand" && Flag(o, "payable"));
            bool canCast = opts.Any(o => o.GetProperty("action").GetString() == "CastSpell" && (Flag(o, "payable") || Flag(o, "affordable")));
            if (!canLand && !canCast)
            {
                var act = opts.FirstOrDefault(o => o.GetProperty("action").GetString() == "ActivateAbility" && Flag(o, "affordable") && !Flag(o, "payable")
                    && !(o.TryGetProperty("sentence", out var s) && s.ValueKind == JsonValueKind.String && s.GetString()!.Contains(": Add ", StringComparison.Ordinal)));
                if (act.ValueKind != JsonValueKind.Undefined) return (new[] { act.GetProperty("i").GetInt32() }, Array.Empty<int[]>());
            }
        }
        return Bold(prompt, view);
    }

    private static void Answer(Ui ui, JsonElement prompt, (int[] Pick, int[][] Pairs) a)
    {
        var res = ui.Post("/api/answer", new { requestId = Rid(prompt), pick = a.Pick, pairs = a.Pairs });
        if (!res.GetProperty("ok").GetBoolean()) ClickFirst(ui, prompt);
    }

    private static string? WaitEnd(Ui ui)
    {
        for (int n = 0; n < 2000; n++)
        {
            var st = StateOf(ui);
            if (st.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) return st.GetProperty("game").GetProperty("end").GetRawText();
            Thread.Sleep(10);
        }
        return null;
    }

    // ---------------------------------------------------------------- §6.1

    private static void BackShape()
    {
        var view = BaseView();
        var opts = ImmutableArray.Create(new TargetOption(TargetType.Player, 1, "p1", null), new TargetOption(TargetType.Player, 2, "p2", null));
        var staged = new TargetSelectionRequest(3, 0, 101, "x", "player", opts) { Cancelable = true };
        var trigger = new TargetSelectionRequest(4, 0, 101, "x", "player", opts);
        Assert(PromptJson(staged, view).Contains("\"cancelable\":true"), "a cancelable request is marked");
        Assert(PromptJson(trigger, view).Contains("\"cancelable\":false"), "any other is marked false");
        var c = Prompts.Cancel(staged, 3, out var err);
        Assert(c is CancelResponse cr && cr.RequestId == 3 && cr.PlayerIndex == 0, "Back on a cancelable request is a CancelResponse: " + err);
        Assert(Prompts.Cancel(trigger, 4, out err) == null && err!.Contains("cannot be backed out of"), "Back on any other is refused by the page");
        Assert(Prompts.Cancel(staged, 2, out err) == null && err!.Contains("pending"), "Back names the request it answers");
        var js = AppJs();
        Assert(js.Contains("if (p.cancelable) btns = btns.concat([btn(\"Back\", back)]);"), "app.js: Back on every cancelable prompt");
        int at = js.IndexOf("async function back()", StringComparison.Ordinal);
        Assert(at >= 0 && js.IndexOf("cancel: true", at, StringComparison.Ordinal) > at, "app.js: Back posts cancel");
    }

    /// <summary>
    /// Plays page games with the driver; at the first cancelable prompt of each kind (per game) it presses Back and checks
    /// that the next prompt is a priority request whose view equals the one before the start. Returns the kinds met.
    /// </summary>
    private static SortedSet<string> BackGame(string deck, ulong seed, SortedSet<string> met, List<string> lines)
    {
        string recs = Path.Combine(Path.GetTempPath(), $"mtgplay-back-{Environment.ProcessId}-{deck}-{seed}.jsonl");
        File.Delete(recs);
        var backedThisGame = new HashSet<string>(StringComparer.Ordinal);
        int cancels = 0;
        using (var ui = new Ui(UiOpts(records: recs)))
        {
            ui.Post("/api/new", new { deck, seed });
            string? lastPriority = null, lastDeclare = null;
            for (int n = 0; n < 50000; n++)
            {
                var st = StateOf(ui);
                if (st.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
                var view = st.GetProperty("view");
                var prompt = view.GetProperty("prompt");
                string kind = Kind(prompt);
                if (kind == nameof(PriorityActionRequest)) lastPriority = ViewSansRequest(st);
                if (kind == nameof(DeclareAttackersRequest)) lastDeclare = ViewSansRequest(st);
                if (Flag(prompt, "cancelable") && backedThisGame.Add(kind))
                {
                    Assert(lastPriority != null, "a cancelable prompt comes after a priority");
                    var res = ui.Post("/api/answer", new { requestId = Rid(prompt), cancel = true });
                    Assert(res.GetProperty("ok").GetBoolean(), $"{deck} seed {seed}: Back at {kind} refused: {res}");
                    cancels++;
                    var after = StateOf(ui);
                    var p2 = after.GetProperty("view").GetProperty("prompt");
                    // Back from an attack's cost declares attackers again (508.1; PLAYER_API 4d); every other Back returns to priority.
                    bool attack = kind == nameof(AttackCostRequest);
                    Eq(Kind(p2), attack ? nameof(DeclareAttackersRequest) : nameof(PriorityActionRequest), $"after Back at {kind}");
                    Assert(ViewSansRequest(after) == (attack ? lastDeclare : lastPriority), $"{deck} seed {seed}: Back at {kind} changed the view");
                    Assert(after.GetProperty("game").GetProperty("lastRejection").ValueKind == JsonValueKind.Null, "no rejection");
                    if (met.Add(kind)) lines.Add($"  {kind}: {deck} seed {seed}, turn {view.GetProperty("turn").GetInt32()}");
                    continue;
                }
                Answer(ui, prompt, Driver(prompt, view));
            }
            var end = WaitEnd(ui);
            Assert(end != null, $"{deck} seed {seed}: the game ends");
            using var e = JsonDocument.Parse(end!);
            Assert(e.RootElement.GetProperty("replayOk").GetBoolean(), $"{deck} seed {seed}: the game replays from its log (P4)");
        }
        var line = File.ReadAllText(recs);
        File.Delete(recs);
        Assert(line.Contains("\"replayOk\":true"), "the record says replayOk");
        lines.Add($"  {deck} seed {seed}: {cancels} Back presses, replays");
        return met;
    }

    private static void BackEverywhere()
    {
        var met = new SortedSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        var want = new[] { nameof(TargetSelectionRequest), nameof(ManaSourcesRequest), nameof(ManaPaymentRequest), nameof(AbilityTargetsRequest),
            nameof(AbilityCostChoiceRequest), nameof(AbilityManaPaymentRequest) };
        foreach (var (deck, seed) in new[] { ("frodo", 0UL), ("dain", 0UL), ("vrondiss", 0UL), ("slow_samurai", 0UL) })
        {
            BackGame(deck, seed, met, lines);
            if (want.All(met.Contains)) break;
        }
        foreach (var l in lines) Console.WriteLine(l);
        Console.WriteLine("  cancelable kinds never reached: " + (want.Where(k => !met.Contains(k)).DefaultIfEmpty("none").Aggregate((a, b) => a + ", " + b)));
        Assert(met.Contains(nameof(ManaSourcesRequest)), "the decks reach a cancelable mana sources prompt");

        // The cancel is a logged answer (I8): a runner game with Back in it carries "cancel" in its log and replays.
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        for (int n = 0; n < 50000; n++)
        {
            var st = StateOf(ui);
            var prompt = st.GetProperty("view").GetProperty("prompt");
            if (Flag(prompt, "cancelable"))
            {
                Assert(ui.Post("/api/answer", new { requestId = Rid(prompt), cancel = true }).GetProperty("ok").GetBoolean(), "Back");
                break;
            }
            Answer(ui, prompt, Driver(prompt, st.GetProperty("view")));
        }
        var log = GameSerialization.LogToJson(ui.Server.Game!.Engine.Log);
        Assert(log.Contains("\"cancel\"", StringComparison.Ordinal), "the log carries the cancel");
        var replay = EngineAccess.Replay(ui.Server.Game!.Engine);
        Assert(replay.Ok, "a log with a cancel replays: " + replay.FirstDifference);
    }

    // ---------------------------------------------------------------- §6.2

    private static void SacrificeLabel()
    {
        var view = BaseView();
        var w = new ManaPool(1, 0, 0, 0, 0, 0);
        var req = new ManaSourcesRequest(9, 0, ManaCost.Parse("{2}"), new ManaPool(0, 0, 0, 0, 0, 0),
            ImmutableArray.Create(new ManaSourceOption(40, PriorityActionType.ActivateManaAbility, 0, null, w),
                new ManaSourceOption(41, PriorityActionType.ActivateAbility, 0, ManaColor.White, w) { Sacrifices = true }),
            ImmutableArray.Create(0, 1), null, null, null) { Cancelable = true };
        var json = PromptJson(req, view);
        Assert(json.Contains("\"sacrifices\":false") && json.Contains("\"sacrifices\":true"), "each source says whether it is sacrificed");
        Assert(json.Contains("\"suggested\":[0,1]"), "Tap for me is the engine's suggestion");
        var js = AppJs();
        Assert(js.Contains("return o.sacrifices ? \"Sacrifice \" + optionText(p, o) + \": add \" + o.makes : optionText(p, o) + \" (\" + o.makes + \")\";"),
            "app.js: \"Sacrifice Treasure: add {W}\"");
        Assert(js.Contains("btn(\"Tap for me\", () => answer(p.suggested.slice()), \"primary\")"), "app.js: Tap for me sends the suggestion");
    }

    // ---------------------------------------------------------------- §6.3

    private static void RefusedDimmedCast()
    {
        var js = AppJs();
        Assert(!js.Contains("askStartAnyway") && !js.Contains("Start anyway"), "app.js: part A's Start anyway step is gone");
        Assert(js.Contains("run: () => answer([a.i]) });"), "app.js: a dimmed action is sent as it is");
        Assert(js.Contains("return r.startsWith(\"Can't \") ? r : \"That didn’t work: \" + r + \" Try again.\";"), "app.js: the refusal is shown as it is");
        Assert(js.Contains("S.game.lastRejection))) return;"), "app.js: auto-pass never passes over a shown refusal");

        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        for (int n = 0; n < 50000; n++)
        {
            var st = StateOf(ui);
            Assert(st.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game ended before a dimmed cast was offered");
            var view = st.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            if (Kind(prompt) == nameof(PriorityActionRequest))
            {
                var dim = prompt.GetProperty("options").EnumerateArray().FirstOrDefault(o => o.GetProperty("action").GetString() == "CastSpell"
                    && !Flag(o, "payable") && !Flag(o, "affordable"));
                if (dim.ValueKind != JsonValueKind.Undefined)
                {
                    string before = ViewSansRequest(st);
                    int rid = Rid(prompt);
                    int rej = st.GetProperty("game").GetProperty("rejections").GetInt32();
                    var res = ui.Post("/api/answer", new { requestId = rid, pick = new[] { dim.GetProperty("i").GetInt32() } });
                    Assert(!res.GetProperty("ok").GetBoolean(), "the engine refuses the start: " + res);
                    string why = res.GetProperty("rejected").GetString()!;
                    string name = view.GetProperty("cards").GetProperty(dim.GetProperty("def").GetString()!).GetProperty("name").GetString()!;
                    Assert(why.StartsWith("Can't cast " + name + ": it costs ", StringComparison.Ordinal) && why.EndsWith("If you have another way to make mana, make it first.", StringComparison.Ordinal),
                        "the engine's refusal text: " + why);
                    var after = StateOf(ui);
                    Eq(after.GetProperty("game").GetProperty("lastRejection").GetString(), why, "the page shows the message as it is");
                    var p2 = after.GetProperty("view").GetProperty("prompt");
                    Eq(Kind(p2), nameof(PriorityActionRequest), "still at priority");
                    Eq(Rid(p2), rid, "the same priority request");
                    Assert(ViewSansRequest(after) == before, "nothing changed");
                    Eq(after.GetProperty("game").GetProperty("rejections").GetInt32(), rej + 1, "counted as the human seat's rejection (P5)");
                    Console.WriteLine($"  turn {view.GetProperty("turn").GetInt32()}: \"{why}\"");
                    return;
                }
            }
            Answer(ui, prompt, Driver(prompt, view));
        }
        throw new Exception("no dimmed cast in 50,000 answers");
    }

    // ---------------------------------------------------------------- §6.4

    private sealed class NoSeat : IAgent
    {
        public string Name => "x"; public string Version => "0"; public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c) => throw new NotSupportedException();
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => null;
    }

    private static void RefusedTargetAgents()
    {
        Eq(new RandomAgent().Version, "1.10.0", "random-1 version");
        Eq(new Random2Agent().Version, "1.10.0", "random-2 version");
        var ward = ManaCost.Parse("{2}");
        foreach (var make in new Func<IAgent>[] { () => new RandomAgent(), () => new Random2Agent() })
        {
            foreach (bool ability in new[] { false, true })
            {
                var opts = ImmutableArray.Create(new TargetOption(TargetType.Player, 10, "a", ward), new TargetOption(TargetType.Player, 11, "b", null),
                    new TargetOption(TargetType.Player, 12, "c", null), new TargetOption(TargetType.Player, 2, "p", null));
                DecisionRequest Req(bool cancelable) => ability
                    ? new AbilityTargetsRequest(5, 0, 30, 1, "d", opts, null) { Cancelable = cancelable }
                    : new TargetSelectionRequest(5, 0, 101, "spell", "player", opts) { Cancelable = cancelable };
                for (ulong seed = 0; seed < 20; seed++)
                {
                    var agent = make();
                    var ctx = new AgentContext(0, new SplitMix64(seed), null!);
                    var req = Req(true);
                    var first = agent.Decide(req, ctx);
                    var t0 = Targets(first)[0];
                    Assert(t0.Id != 10, "the first pick avoids the warded option while others exist");
                    var seen = new List<int> { t0.Id };
                    DecisionResponse prev = first;
                    for (int attempt = 1; attempt <= 4; attempt++)
                    {
                        var next = agent.FollowUp(req, prev, "Can't cast spell targeting x: …", attempt, ctx);
                        Assert(next != null, "a follow-up");
                        if (attempt == 4) { Assert(next is CancelResponse c && c.RequestId == 5 && c.PlayerIndex == 0, "every option refused: cancel"); break; }
                        Assert(next!.GetType() == first.GetType(), "a target answer of the same kind");
                        seen.Add(Targets(next)[0].Id);
                        prev = next;
                    }
                    Eq(seen.Distinct().Count(), 4, "each option tried once");
                    Eq(seen[^1], 10, "the warded option is tried last");
                    // Not cancelable (a trigger's target): after every option, no follow-up, so P5 ends the game.
                    var agent2 = make();
                    var ctx2 = new AgentContext(0, new SplitMix64(seed), null!);
                    var r2 = Req(false);
                    DecisionResponse p2 = agent2.Decide(r2, ctx2);
                    for (int attempt = 1; attempt <= 3; attempt++) p2 = agent2.FollowUp(r2, p2, "refused", attempt, ctx2)!;
                    Assert(agent2.FollowUp(r2, p2, "refused", 4, ctx2) == null, "not cancelable: no follow-up after every option");
                }
            }
        }
        // The random order comes from the agent's own stream: two seeds give different orders somewhere.
        var orders = new HashSet<string>();
        for (ulong seed = 0; seed < 20; seed++)
        {
            var opts = Enumerable.Range(0, 5).Select(i => new TargetOption(TargetType.Player, 100 + i, "o", null)).ToImmutableArray();
            var req = new TargetSelectionRequest(1, 0, 101, "s", "player", opts) { Cancelable = true };
            var a = new RandomAgent(); var ctx = new AgentContext(0, new SplitMix64(seed), null!);
            DecisionResponse prev = a.Decide(req, ctx);
            var ids = new List<int> { Targets(prev)[0].Id };
            for (int k = 1; k < 5; k++) { prev = a.FollowUp(req, prev, "r", k, ctx)!; ids.Add(Targets(prev)[0].Id); }
            orders.Add(string.Join(",", ids));
        }
        Assert(orders.Count > 1, "the retry order is drawn");
        // Other rejections keep their old rules: a priority answer has no follow-up.
        var pr = new PriorityActionRequest(2, 0, TurnStep.Main1, true, ImmutableArray<AvailableAction>.Empty);
        Assert(new RandomAgent().FollowUp(pr, new PriorityActionResponse(2, 0, PriorityActionType.Pass, 0, 0), "no", 1, new AgentContext(0, new SplitMix64(1), null!)) == null,
            "a refused start has no follow-up");
    }

    private static ImmutableArray<Target> Targets(DecisionResponse r) => r switch
    {
        TargetSelectionResponse t => t.Targets,
        AbilityTargetsResponse a => a.Targets,
        _ => throw new Exception("not a target answer: " + r.GetType().Name),
    };

    private static void RefusedTargetRunner()
    {
        // The pinned decks have no ward and no target-dependent cost, so no live game is refused a target; this checks the
        // runner's counting with an agent whose every target answer is refused once (a target the request does not list).
        var setup = Runner.Prepare(DecksDir, new[] { "frodo", "dain", "slow_samurai", "vrondiss" });
        var agents = Enumerable.Range(0, 4).Select(_ => (IAgent)new BadFirstTarget(new Random2Agent())).ToArray();
        var res = Runner.PlayGame(setup, agents, 0, new RunOptions(), keepLog: false);
        Console.WriteLine($"  seed 0: endedBy {res.EndedBy}, retries {string.Join(",", res.TargetRetries)}, cancels {string.Join(",", res.Cancels)}, rejections {string.Join(",", res.Rejections)}");
        Assert(res.TargetRetries.Sum() > 0, "refused targets were followed up and counted");
        Assert(res.Rejections.All(x => x == 0), "a followed-up refusal is not a P5 rejection");
        Assert(res.ReplayOk, "replays");
        Assert(!res.RecordLine.Contains("etries", StringComparison.Ordinal) && !res.RecordLine.Contains("ancel", StringComparison.Ordinal), "the record is unchanged (play-record/2)");
        var cli = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Cli", "Program.cs"));
        Assert(cli.Contains("\"play-summary/4\"") && cli.Contains("w.WriteStartObject(\"targetRetries\")") && cli.Contains("w.WriteStartObject(\"cancels\")"),
            "the run summary carries both counts (play-summary/3)");
    }

    /// <summary>Test only: answers a target request first with an id it does not list, then follows its inner agent.</summary>
    private sealed class BadFirstTarget : IAgent
    {
        private readonly IAgent _inner;
        public BadFirstTarget(IAgent inner) => _inner = inner;
        public string Name => _inner.Name; public string Version => _inner.Version; public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c) => r switch
        {
            TargetSelectionRequest t => new TargetSelectionResponse(t.RequestId, t.PlayerIndex, ImmutableArray.Create(new Target(TargetType.Player, 999999))),
            AbilityTargetsRequest t when t.Cancelable => new AbilityTargetsResponse(t.RequestId, t.PlayerIndex, ImmutableArray.Create(new Target(TargetType.Player, 999999))),
            _ => _inner.Decide(r, c),
        };
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    // ---------------------------------------------------------------- §6.5

    private static void TreasurePageGame()
    {
        const string deck = "frodo";
        string recs = Path.Combine(Path.GetTempPath(), "mtgplay-treasure-" + Environment.ProcessId + ".jsonl");
        ulong? used = null;
        string? found = null;
        for (ulong seed = 0; seed < 20UL && used == null; seed++)
        {
            File.Delete(recs);
            using var ui = new Ui(UiOpts(records: recs));
            ui.Post("/api/new", new { deck, seed });
            bool done = false;
            for (int n = 0; n < 50000; n++)
            {
                var st = StateOf(ui);
                if (st.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
                var view = st.GetProperty("view");
                var prompt = view.GetProperty("prompt");
                if (!done && Kind(prompt) == nameof(PriorityActionRequest) && TreasurePoint(ui, prompt) is (int i, string def, int treasure))
                {
                    found = CastWithTreasure(ui, prompt, i, def, treasure, view);
                    done = true;
                    continue;
                }
                if (!done && Kind(prompt) == nameof(PriorityActionRequest) && SpareLand(ui, prompt) is int tap)
                {
                    // Before the point: in its own upkeep, with a Treasure and a 2-mana spell, the seat taps its other
                    // lands for mana (the mana empties at the step's end), keeping one land untapped for its main phase.
                    Answer(ui, prompt, (new[] { tap }, Array.Empty<int[]>()));
                    continue;
                }
                Answer(ui, prompt, done ? Driver(prompt, view) : Saver(ui, prompt, view));
            }
            if (!done) { Console.WriteLine($"  {deck} seed {seed}: the point was never reached"); continue; }
            var end = WaitEnd(ui);
            Assert(end != null, "the game ends");
            using var e = JsonDocument.Parse(end!);
            Assert(e.RootElement.GetProperty("replayOk").GetBoolean(), "the game replays from its log (P4)");
            used = seed;
        }
        Assert(used != null, "no seed of 0-19 reaches a land, a Treasure and a 2-mana spell");
        Console.WriteLine($"  {deck} seed {used}: {found}");
        var line = File.ReadAllBytes(recs);
        File.Delete(recs);
        Assert(line.Length > 0, "the record was written");
        // The cross-os job compares this file between Windows and Linux (P3).
        Directory.CreateDirectory(Path.Combine(Root, "out"));
        File.WriteAllBytes(Path.Combine(Root, TreasurePageFile), line);
    }

    /// <summary>
    /// The acceptance test's seat before the point: Bold, except that it never casts by a plan that sacrifices a source
    /// (a Treasure), so a Treasure it makes is kept until the point, and it keeps its spells of mana value 2 in hand
    /// until then (except the ones that make Treasures: Gold Pan and Goldvein Pick cost 2).
    /// </summary>
    private static (int[], int[][]) Saver(Ui ui, JsonElement prompt, JsonElement view)
    {
        if (Kind(prompt) != nameof(PriorityActionRequest)) return Bold(prompt, view);
        var seat = ui.Server.Game!.SeatHandle(0);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var p in prompt.EnumerateObject())
            {
                if (p.Name != "options") { p.WriteTo(w); continue; }
                w.WriteStartArray("options");
                foreach (var o in p.Value.EnumerateArray())
                {
                    if (o.TryGetProperty("plan", out var plan) && plan.EnumerateArray().Any(st => Flag(st, "sacrifices"))) continue;
                    if (o.GetProperty("action").GetString() == "CastSpell" && seat.CardFacts(o.GetProperty("def").GetString()!) is { ManaValue: 2 } f
                        && !f.Text.Contains("Treasure", StringComparison.Ordinal)) continue;
                    o.WriteTo(w);
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(ms.ToArray());
        return Bold(doc.RootElement.Clone(), view);
    }

    /// <summary>
    /// In seat 0's own upkeep, while it controls an untapped Treasure, holds a spell of mana value 2 and has more than one
    /// untapped land: the option index of one of those lands' mana abilities (the first listed), else null.
    /// </summary>
    private static int? SpareLand(Ui ui, JsonElement prompt)
    {
        var seat = ui.Server.Game!.SeatHandle(0);
        var v = seat.View();
        if (v.ActivePlayer != 0 || v.Step != TurnStep.Upkeep) return null;
        var mine = v.Battlefield.Where(p => p.Controller == 0 && !p.Tapped).ToList();
        if (!mine.Any(p => p.Subtypes.Contains("Treasure"))) return null;
        if (!v.Self.Hand.Any(h => seat.CardFacts(h.DefinitionId)?.ManaValue == 2 && !(seat.CardFacts(h.DefinitionId)?.Types.Contains("Land") ?? true))) return null;
        var lands = mine.Where(p => p.Types.Contains("Land")).Select(p => p.ObjectId).ToHashSet();
        if (lands.Count < 2) return null;
        foreach (var o in prompt.GetProperty("options").EnumerateArray())
            if (o.GetProperty("action").GetString() == "ActivateManaAbility" && lands.Contains(o.GetProperty("oid").GetInt32()))
                return o.GetProperty("i").GetInt32();
        return null;
    }

    /// <summary>
    /// The point §6 item 5 names, read from seat 0's own handle (P2): it controls exactly one untapped land and an
    /// untapped Treasure, its pool is empty, and it holds a spell of mana value 2 offered as affordable and not payable
    /// whose engine plan is that land and that Treasure.
    /// Returns the option index, the spell's definition and the Treasure's object id.
    /// </summary>
    private static (int, string, int)? TreasurePoint(Ui ui, JsonElement prompt)
    {
        var seat = ui.Server.Game!.SeatHandle(0);
        var v = seat.View();
        var pool = v.Self.ManaPool;
        if (pool.White + pool.Blue + pool.Black + pool.Red + pool.Green + pool.Colorless != 0 || !pool.Tagged.IsDefaultOrEmpty) return null;
        var mine = v.Battlefield.Where(p => p.Controller == 0 && !p.Tapped).ToList();
        if (mine.Count(p => p.Types.Contains("Land")) != 1) return null;
        var treasure = mine.FirstOrDefault(p => p.Subtypes.Contains("Treasure"));
        if (treasure == null) return null;
        foreach (var o in prompt.GetProperty("options").EnumerateArray())
        {
            if (o.GetProperty("action").GetString() != "CastSpell" || Flag(o, "payable") || !Flag(o, "affordable")) continue;
            string def = o.GetProperty("def").GetString()!;
            if (seat.CardFacts(def)?.ManaValue != 2) continue;
            // The engine's plan for it is the land and the Treasure (no other source pays).
            var plan = o.GetProperty("plan").EnumerateArray().Select(x => x.GetProperty("oid").GetInt32()).ToHashSet();
            var land = mine.First(p => p.Types.Contains("Land")).ObjectId;
            if (plan.SetEquals(new[] { land, treasure.ObjectId })) return (o.GetProperty("i").GetInt32(), def, treasure.ObjectId);
        }
        return null;
    }

    /// <summary>Casts the spell and answers the sources prompt with the engine's suggestion ("Tap for me").</summary>
    private static string CastWithTreasure(Ui ui, JsonElement prompt, int i, string def, int treasure, JsonElement view0)
    {
        var seat = ui.Server.Game!.SeatHandle(0);
        string name = seat.CardFacts(def)!.Name;
        int turn = view0.GetProperty("turn").GetInt32();
        int logBefore = ui.Server.Game!.Engine.Log.Count;
        Assert(ui.Post("/api/answer", new { requestId = Rid(prompt), pick = new[] { i } }).GetProperty("ok").GetBoolean(), "the cast starts");
        var st = StateOf(ui);
        var p = st.GetProperty("view").GetProperty("prompt");
        Eq(Kind(p), nameof(ManaSourcesRequest), "the engine asks which sources");
        Assert(Flag(p, "cancelable"), "the sources prompt has Back");
        var sug = p.GetProperty("suggested").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        var opts = p.GetProperty("options").EnumerateArray().ToList();
        Assert(sug.Any(k => opts[k].GetProperty("oid").GetInt32() == treasure && Flag(opts[k], "sacrifices")), "the engine's plan sacrifices the Treasure");
        Assert(ui.Post("/api/answer", new { requestId = Rid(p), pick = sug }).GetProperty("ok").GetBoolean(), "Tap for me is accepted");
        // Any allocation step that follows: the page's default.
        for (int n = 0; n < 5; n++)
        {
            var s2 = StateOf(ui);
            var q = s2.GetProperty("view").GetProperty("prompt");
            if (Kind(q) != nameof(ManaPaymentRequest)) break;
            ClickFirst(ui, q);
        }
        var log = ui.Server.Game!.Engine.Log.Skip(logBefore).ToList();
        Assert(log.OfType<SpellCastEvent>().Any(e => e.Controller == 0 && e.DefinitionId == def), $"{name} is cast");
        var v = seat.View();
        Assert(!v.Battlefield.Any(x => x.ObjectId == treasure), "the Treasure is gone (sacrificed; a token ceases to exist)");
        return $"turn {turn}: cast {name} (mana value 2) with one land and a Treasure by the engine's plan; the Treasure was sacrificed";
    }
}
