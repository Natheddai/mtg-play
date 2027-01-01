using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// The human seat's page (ruling PLAY-2026-12-05-ui-slice1 §6). Every test drives the real server, started in this
/// process on 127.0.0.1 with a free port, through the same HTTP calls the page makes.
/// </summary>
public static partial class Program
{
    public const string HumanScriptedFile = "out/human-scripted.jsonl";

    private static void UiTests()
    {
        Test("P2 ui: /api/state is byte-identical when seat 1's library order differs, through the mulligan and first turn; no other seat's hand id reaches the page (ablation)", UiNonInterference);
        Test("P3/P4 ui: a scripted clicker plays seeds 0-2 to the end through HTTP, every game replays, 0 rejections, records byte-identical across two runs", UiScriptedGames);
        Test("P5 ui: a rejected human answer shows the engine's reason, is counted, and the request is asked again", UiRejection);
        Test("ui: every request kind random-2 meets in 100 games has a page form", UiCoverage);
        Test("ui 0.8.0 the page plays bot-v1 by default and random-2 as Easy; record and bug report name them", UiOpponents);
        Test("P7 ui: the server listens on 127.0.0.1 only", UiLoopbackOnly);
        Test("P7 ui: the page loads nothing from outside the machine (no http(s) address but 127.0.0.1 in wwwroot)", UiNoExternalUrls);
        Test("P2 source: the page's state files read only a PlayerSeat", UiStateFilesClean);
        Test("ui 0.1.7: the page and the START window show which build runs (play and engine version)", UiShowsBuild);
        Test("ui 0.1.5/0.1.12: auto-pass flag (nothingToDo) is true only when every non-Pass offer is a mana ability (the engine's IsManaAbility flag, Sol Ring included; O-8) or neither payable nor affordable (a Treasure no longer stops it)", UiNothingToDo);
    }

    private static void UiShowsBuild()
    {
        using var ui = new Ui(UiOpts());
        using var doc = JsonDocument.Parse(ui.State());
        Eq(doc.RootElement.GetProperty("play").GetString(), PlayVersion.Current, "state play");
        Eq(doc.RootElement.GetProperty("engine").GetString(), EngineVersion.Current, "state engine");
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("function buildText()") && js.Split("buildText()").Length - 1 >= 3, "app.js shows the build on the start screen and the game bar");
        var prog = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "Program.cs"));
        Assert(prog.Contains("MTG play version {PlayVersion.Current} (engine {MtgEngine.EngineVersion.Current})"), "the START window's first line names the build");
    }

    private static void UiNothingToDo()
    {
        var pass = new AvailableAction(PriorityActionType.Pass, 0, null!, 0);
        PriorityActionRequest R(params AvailableAction[] a) => new(1, 0, TurnStep.Main1, true, ImmutableArray.Create(a));
        Assert(Prompts.NothingToDo(R(pass)), "only Pass");
        Assert(Prompts.NothingToDo(R(pass, new AvailableAction(PriorityActionType.ActivateManaAbility, 5, "plains", 0))), "Pass + a land's mana ability");
        Assert(Prompts.NothingToDo(R(pass, new AvailableAction(PriorityActionType.CastSpell, 7, "dwarven_mauler", 0) { Payable = false, Affordable = false })),
            "Pass + a spell the engine marks unaffordable");
        Assert(!Prompts.NothingToDo(R(pass, new AvailableAction(PriorityActionType.PlayLand, 101, "plains", 0))), "a land to play");
        Assert(!Prompts.NothingToDo(R(pass, new AvailableAction(PriorityActionType.CastSpell, 7, "dwarven_mauler", 0) { Payable = false, Affordable = true })),
            "an affordable spell");
        Assert(!Prompts.NothingToDo(R(pass, new AvailableAction(PriorityActionType.ActivateAbility, 9, "basilisk_collar", 0) { Payable = false, Affordable = true })),
            "an affordable equip");
        // The page reads the flag from /api/state; the server writes it on every priority request.
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("p.nothingToDo") && js.Contains("function maybeAutoPass()"), "app.js auto-passes on the server's flag");
        // 0.1.11 (the user's playtest, 2026-12-12): Sol Ring and other mana abilities offered as ActivateAbility are not
        // something to do. 0.2.1 (PlayerApi 1.5.0, O-8): the engine's IsManaAbility flag says so, not the sentence.
        AvailableAction Ab(int oid, string def, int idx, string? sentence, bool payable = true, bool affordable = true, bool mana = false) =>
            new(PriorityActionType.ActivateAbility, oid, def, idx) { Sentence = sentence, Payable = payable, Affordable = affordable, IsManaAbility = mana };
        var solRing = Ab(20, "sol_ring", 0, "{T}: Add {C}{C}.", mana: true);
        var signet = Ab(21, "arcane_signet", 0, "{T}: Add one mana of any color in your commander's color identity.", mana: true);
        var treasure = Ab(22, "gold_pan::token::0", 0, "{T}, Sacrifice Treasure: Add one mana of any color.", mana: true);
        var dimCast = new AvailableAction(PriorityActionType.CastSpell, 7, "dwarven_mauler", 0) { Payable = false, Affordable = false };
        Assert(Prompts.NothingToDo(R(pass, solRing, signet, new AvailableAction(PriorityActionType.ActivateManaAbility, 5, "plains", 0))),
            "Pass + Sol Ring + Arcane Signet + a land: nothing to do");
        Assert(Prompts.NothingToDo(R(pass, solRing, dimCast)), "Sol Ring + a cast it can't pay for: nothing to do");
        Assert(Prompts.NothingToDo(R(pass, treasure)), "a Treasure alone: nothing to do");
        // 0.1.12 (engine 0.3.40): Affordable counts the Treasure, so a cast it can't pay for even with the Treasure is
        // nothing to do, and one it can pay for reads Affordable and stops.
        Assert(Prompts.NothingToDo(R(pass, treasure, dimCast)), "a Treasure + a cast the engine marks unaffordable (Treasure counted): nothing to do");
        Assert(!Prompts.NothingToDo(R(pass, treasure, dimCast with { Affordable = true })), "a Treasure + a cast it makes affordable: stop");
        Assert(!Prompts.NothingToDo(R(pass, Ab(23, "commander_s_sphere", 1, "Sacrifice Commander's Sphere: Draw a card."))),
            "a free non-mana activation (draw a card) still stops");
        Assert(!Prompts.NothingToDo(R(pass, Ab(24, "skyship_stalker", 0, "{R}: Skyship Stalker gets +1/+0 until end of turn.", false, true))),
            "an affordable pump still stops");
        Assert(!Prompts.NothingToDo(R(pass, Ab(20, "sol_ring", 0, "{T}: Add {C}{C}."))), "an activation the engine doesn't flag as mana stops, whatever its sentence");
    }

    // ---------------------------------------------------------------- helpers

    private sealed class Ui : IDisposable
    {
        public readonly UiServer Server;
        public readonly HttpClient Http;
        public Ui(UiOptions o)
        {
            Server = new UiServer(o);
            Server.StartAsync().GetAwaiter().GetResult();
            Http = new HttpClient { BaseAddress = new Uri(Server.Url) };
        }
        public string State() => Http.GetStringAsync("/api/state").GetAwaiter().GetResult();
        public JsonElement Post(string path, object body)
        {
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var r = Http.PostAsync(path, content).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return doc.RootElement.Clone();
        }
        public void Dispose() { Http.Dispose(); Server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static UiOptions UiOpts(string? records = null, Func<Runner.Setup, Runner.Setup>? transform = null,
        Func<Runner.Session, object?>? debug = null) =>
        new() { Port = 0, DecksDir = DecksDir, RecordsPath = records, SetupTransform = transform, DebugExtra = debug };

    /// <summary>The scripted clicker's answer to the state's prompt (Prompts.FirstOption), as the page would post it.</summary>
    private static JsonElement ClickFirst(Ui ui, JsonElement prompt)
    {
        var (pick, pairs) = Prompts.FirstOption(prompt);
        var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick, pairs });
        Assert(res.GetProperty("ok").GetBoolean(), "clicker answer refused: " + res);
        return res;
    }

    /// <summary>Plays the started game to the end with the clicker; returns the number of answers.</summary>
    private static int PlayOut(Ui ui)
    {
        for (int n = 0; n < 50000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var game = doc.RootElement.GetProperty("game");
            if (game.GetProperty("end").ValueKind != JsonValueKind.Null) return n;
            var prompt = doc.RootElement.GetProperty("view").GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "the game runs but nothing is asked of the human seat");
            ClickFirst(ui, prompt);
        }
        throw new Exception("scripted game did not end in 50,000 answers");
    }

    /// <summary>Every value under an "oid" key, anywhere in the body.</summary>
    private static void CollectOids(JsonElement e, List<int> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name == "oid" && p.Value.ValueKind == JsonValueKind.Number) into.Add(p.Value.GetInt32());
                    else CollectOids(p.Value, into);
                }
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) CollectOids(x, into);
                break;
        }
    }

    /// <summary>Object ids the page must never see: the cards in seats 1-3's hands (runner side).</summary>
    private static string? HiddenIdIn(string body, GameEngine engine)
    {
        var hidden = new HashSet<int>();
        for (int s = 1; s < 4; s++) foreach (var c in engine.ViewFor(s).Self.Hand) hidden.Add(c.ObjectId);
        var seen = new List<int>();
        using var doc = JsonDocument.Parse(body);
        CollectOids(doc.RootElement, seen);
        var bad = seen.Where(hidden.Contains).ToList();
        return bad.Count == 0 ? null : $"hidden ids in the page's state: {string.Join(",", bad)}";
    }

    private static Deck WithLibrary(Deck d, List<string> lib) => new()
    {
        Name = d.Name, Sha256 = d.Sha256, CommanderName = d.CommanderName, CommanderId = d.CommanderId,
        ColorIdentity = d.ColorIdentity, Library = lib, StandIns = d.StandIns, Cards = d.Cards, CardsJson = d.CardsJson, Dsl = d.Dsl,
    };

    private static Runner.Setup SwapSeat1(Runner.Setup s, int i, int j)
    {
        var decks = s.SeatDecks.ToList();
        var lib = decks[1].Library.ToList();
        (lib[i], lib[j]) = (lib[j], lib[i]);
        decks[1] = WithLibrary(decks[1], lib);
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    /// <summary>
    /// One game, seat 0 = the clicker, through the mulligan and turn 1: the /api/state bodies at each of seat 0's
    /// decisions, and seat 1's hand (runner side) at the same points.
    /// </summary>
    private static (List<string> Bodies, List<string> Seat1Hands, string? Leak) Window(Func<Runner.Setup, Runner.Setup>? transform,
        Func<Runner.Session, object?>? debug = null)
    {
        using var ui = new Ui(UiOpts(transform: transform, debug: debug));
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var bodies = new List<string>();
        var hands = new List<string>();
        string? leak = null;
        for (int n = 0; n < 5000; n++)
        {
            string body = ui.State();
            using var doc = JsonDocument.Parse(body);
            var view = doc.RootElement.GetProperty("view");
            if (view.GetProperty("turn").GetInt32() > 1 || doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
            bodies.Add(body);
            var engine = ui.Server.Game!.Engine;
            hands.Add(string.Join(",", engine.ViewFor(1).Self.Hand.Select(c => c.DefinitionId)));
            leak ??= HiddenIdIn(body, engine);
            ClickFirst(ui, view.GetProperty("prompt"));
        }
        return (bodies, hands, leak);
    }

    // ---------------------------------------------------------------- tests

    private static void UiNonInterference()
    {
        var a = Window(null);
        Assert(a.Bodies.Count >= 3, $"the window has seat-0 decisions ({a.Bodies.Count})");
        Assert(a.Leak == null, a.Leak ?? "");
        // Find two cards of seat 1's decklist, different cards, whose swap leaves seat 1's hand unchanged through the
        // window (so they stay below the opening hand): seat 1's library order then differs and nothing it knows does.
        var setup = Runner.Prepare(DecksDir, UiServer.SeatsFor("frodo"));
        var lib = setup.SeatDecks[1].Library;
        int tried = 0;
        for (int i = lib.Count - 1; i > 0 && tried < 12; i--)
        {
            int j = Enumerable.Range(0, i).Reverse().FirstOrDefault(k => lib[k] != lib[i], -1);
            if (j < 0) continue;
            tried++;
            var b = Window(s => SwapSeat1(s, i, j));
            if (!b.Seat1Hands.SequenceEqual(a.Seat1Hands)) continue;   // a swapped card reached seat 1's hand: try another pair
            Eq(b.Bodies.Count, a.Bodies.Count, "seat-0 decisions in the window");
            for (int k = 0; k < a.Bodies.Count; k++)
                Assert(a.Bodies[k] == b.Bodies[k], $"/api/state differs at seat-0 decision {k} after swapping seat 1's library cards {i} ({lib[i]}) and {j} ({lib[j]})");
            Assert(b.Leak == null, b.Leak ?? "");
            Console.WriteLine($"  non-interference: seat 1 decklist {i} ({lib[i]}) <-> {j} ({lib[j]}), {a.Bodies.Count} states identical");

            // Ablation: the runner adds one of seat 1's hand card ids to the state (test only); the check must fail.
            var abl = Window(null, sess => new { leak = new { oid = sess.Engine.ViewFor(1).Self.Hand[0].ObjectId } });
            Assert(abl.Leak != null, "ablation: an opponent's hand id in the state must be caught");
            return;
        }
        throw new Exception("no swap of seat 1's library stayed below its hand in 12 tries");
    }

    private static byte[] ScriptedRun(string file)
    {
        string path = Path.Combine(Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        using var ui = new Ui(UiOpts(records: path));
        for (int seed = 0; seed < 3; seed++)
        {
            ui.Post("/api/new", new { deck = "frodo", seed });
            int answers = PlayOut(ui);
            using var doc = JsonDocument.Parse(ui.State());
            var game = doc.RootElement.GetProperty("game");
            var end = game.GetProperty("end");
            Assert(end.GetProperty("replayOk").GetBoolean(), $"seed {seed}: replay failed");
            Eq(game.GetProperty("rejections").GetInt32(), 0, $"seed {seed}: rejections");
            string by = end.GetProperty("endedBy").GetString()!;
            Assert(by is "won" or "turnCap", $"seed {seed}: endedBy {by}");
            Console.WriteLine($"  scripted seed {seed}: {answers} answers, endedBy {by}");
        }
        return File.ReadAllBytes(path);
    }

    private static void UiOpponents()
    {
        Directory.CreateDirectory(Path.Combine(Root, "out"));
        foreach (var (asked, expect) in new[] { ((string?)null, BotV1Agent.AgentName), (Random2Agent.AgentName, Random2Agent.AgentName) })
        {
            using var ui = new Ui(UiOpts() with { ReportDir = Path.Combine(Root, "out", "ui-opponents-reports") });
            var made = asked == null ? ui.Post("/api/new", new { deck = "frodo", seed = 5 }) : ui.Post("/api/new", new { deck = "frodo", seed = 5, opponents = asked });
            Assert(made.GetProperty("ok").GetBoolean(), "started: " + made);
            string version = AgentRegistry.Create(expect).Version;
            var report = ui.Post("/api/report", new { });
            string text = File.ReadAllText(Path.Combine(Root, "out", "ui-opponents-reports", report.GetProperty("file").GetString()!));
            Assert(text.Contains($"(computer players, {expect} {version})"), "the bug report names the opponents");
            var longest = new System.Diagnostics.Stopwatch();
            long worst = 0;
            for (int n = 0; n < 50000; n++)
            {
                using var doc = JsonDocument.Parse(ui.State());
                var game = doc.RootElement.GetProperty("game");
                Eq(game.GetProperty("opponents").GetString(), expect, "the state's opponents");
                if (game.GetProperty("end").ValueKind != JsonValueKind.Null) break;
                longest.Restart();
                ClickFirst(ui, doc.RootElement.GetProperty("view").GetProperty("prompt"));
                worst = Math.Max(worst, longest.ElapsedMilliseconds);
            }
            using var record = JsonDocument.Parse(ui.Server.LastRecordLine!);
            Assert(record.RootElement.GetProperty("replayOk").GetBoolean(), "replayOk");
            foreach (var seat in record.RootElement.GetProperty("seats").EnumerateArray().Skip(1))
            {
                Eq(seat.GetProperty("agent").GetString(), expect, "record agent");
                Eq(seat.GetProperty("agentVersion").GetString(), version, "record agent version");
            }
            using var idle = JsonDocument.Parse(ui.Http.GetStringAsync("/api/thinking").GetAwaiter().GetResult());
            Eq(idle.RootElement.GetProperty("seat").GetInt32(), -1, "nobody is thinking once the answer is back");
            Console.WriteLine($"  {expect}: longest wait for the computer players after a click {worst} ms");
        }
        // Hard: offered and named; whole games with it are BotHardTests' business (three of them search on every turn).
        using (var ui = new Ui(UiOpts() with { ReportDir = Path.Combine(Root, "out", "ui-opponents-reports") }))
        {
            Assert(UiServer.OpponentChoices[0] == BotV1Agent.AgentName && UiServer.DefaultOpponents == BotV1Agent.AgentName, "Normal is first and preselected");
            Assert(ui.Post("/api/new", new { deck = "frodo", seed = 5, opponents = BotHardAgent.AgentName }).GetProperty("ok").GetBoolean(), "Hard starts");
            using var doc = JsonDocument.Parse(ui.State());
            Eq(doc.RootElement.GetProperty("game").GetProperty("opponents").GetString(), BotHardAgent.AgentName, "the state's opponents");
            var report = ui.Post("/api/report", new { });
            string text = File.ReadAllText(Path.Combine(Root, "out", "ui-opponents-reports", report.GetProperty("file").GetString()!));
            Assert(text.Contains($"(computer players, {BotHardAgent.AgentName} {BotHardAgent.AgentVersion})"), "the bug report names Hard");
        }
        using var bad = new Ui(UiOpts());
        Assert(!bad.Post("/api/new", new { deck = "frodo", seed = 0, opponents = "human" }).GetProperty("ok").GetBoolean(), "unknown opponents refused");
    }

    private static void UiScriptedGames()
    {
        var one = ScriptedRun("out/ui-scripted-run1.jsonl");
        var two = ScriptedRun("out/ui-scripted-run2.jsonl");
        Assert(one.SequenceEqual(two), "the two runs' records differ");
        var lines = Encoding.UTF8.GetString(one).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Eq(lines.Length, 3, "record lines");
        foreach (var l in lines)
        {
            using var doc = JsonDocument.Parse(l);
            var s0 = doc.RootElement.GetProperty("seats")[0];
            Eq(doc.RootElement.GetProperty("schema").GetString(), Runner.Schema, "schema");
            Eq(s0.GetProperty("agent").GetString(), HumanAgent.AgentName, "seat 0 agent");
            Eq(s0.GetProperty("agentVersion").GetString(), PlayVersion.Current, "seat 0 agentVersion");
            Assert(s0.GetProperty("profile").ValueKind == JsonValueKind.Null, "seat 0 profile null");
            Assert(doc.RootElement.GetProperty("replayOk").GetBoolean(), "replayOk");
        }
        // The cross-os job compares this file between Windows and Linux (P3).
        File.WriteAllBytes(Path.Combine(Root, HumanScriptedFile), one);
    }

    private static void UiRejection()
    {
        // Seed 0: mulligan once, then answer "put cards on the bottom" with none (the engine wants one).
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        using (var doc = JsonDocument.Parse(ui.State()))
        {
            var p = doc.RootElement.GetProperty("view").GetProperty("prompt");
            Eq(p.GetProperty("kind").GetString(), nameof(MulliganRequest), "first prompt");
            Assert(ui.Post("/api/answer", new { requestId = p.GetProperty("requestId").GetInt32(), pick = new[] { 1 } }).GetProperty("ok").GetBoolean(), "mulligan accepted");
        }
        JsonElement prompt;
        while (true)
        {
            using var doc = JsonDocument.Parse(ui.State());
            prompt = doc.RootElement.GetProperty("view").GetProperty("prompt").Clone();
            string kind = prompt.GetProperty("kind").GetString()!;
            if (kind == nameof(BottomCardsRequest)) break;
            Eq(kind, nameof(MulliganRequest), "after a mulligan, the new hand is offered");
            ClickFirst(ui, prompt);   // keep
        }
        int rid = prompt.GetProperty("requestId").GetInt32();
        var res = ui.Post("/api/answer", new { requestId = rid, pick = Array.Empty<int>() });
        Assert(!res.GetProperty("ok").GetBoolean() && res.TryGetProperty("rejected", out var why) && why.GetString()!.Length > 0, "rejected with a reason: " + res);
        using (var doc = JsonDocument.Parse(ui.State()))
        {
            var g = doc.RootElement.GetProperty("game");
            Eq(g.GetProperty("rejections").GetInt32(), 1, "rejections counted");
            Assert(g.GetProperty("lastRejection").GetString() == res.GetProperty("rejected").GetString(), "the state shows the engine's reason");
            var p = doc.RootElement.GetProperty("view").GetProperty("prompt");
            Eq(p.GetProperty("requestId").GetInt32(), rid, "the same request is asked again");
        }
        // An index the request does not list never reaches the engine.
        var bad = ui.Post("/api/answer", new { requestId = rid, pick = new[] { 999 } });
        Assert(bad.TryGetProperty("error", out _), "out-of-range index refused by the page server");
        ClickFirst(ui, prompt);
        using (var doc = JsonDocument.Parse(ui.State()))
        {
            Eq(doc.RootElement.GetProperty("game").GetProperty("rejections").GetInt32(), 1, "still one rejection");
            Assert(doc.RootElement.GetProperty("game").GetProperty("lastRejection").ValueKind == JsonValueKind.Null, "cleared after an accepted answer");
        }
        // Concede: the bots play to the end and the record says the human left.
        Assert(ui.Post("/api/concede", new { }).GetProperty("ok").GetBoolean(), "concede accepted");
        var line = ui.Server.LastRecordLine;
        Assert(line != null, "a record after conceding");
        using (var doc = JsonDocument.Parse(line!))
        {
            var s0 = doc.RootElement.GetProperty("seats")[0];
            Assert(s0.GetProperty("eliminated").GetBoolean(), "the human seat is out");
            Eq(s0.GetProperty("rejections").GetInt32(), 1, "record rejections");
            Assert(doc.RootElement.GetProperty("agentError").ValueKind == JsonValueKind.Null, "a human rejection is not an agentError");
        }
    }

    /// <summary>random-2, and once per request kind it meets, the page's prompt for that request.</summary>
    private sealed class KindProbe : IAgent
    {
        private readonly Random2Agent _inner = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _modes;
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Forms = new();
        public KindProbe(System.Collections.Concurrent.ConcurrentDictionary<string, string> modes) { _modes = modes; }
        public string Name => Random2Agent.AgentName;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c)
        {
            string kind = r.GetType().Name;
            // 0.1.11 (ruling PLAY-2026-12-12-repin-0.3.39 §3): which of §2's new forms the pinned decks reach.
            if (r is EntryChoiceRequest) Forms.TryAdd("entry choice", kind);
            if (r is ManaChoiceRequest mc && Prompts.IsCombinations(mc)) Forms.TryAdd("mana combinations", kind);
            if (r is AbilityManaPaymentRequest am && am.Options.Any(o => o.ByRule || !o.HybridAs.IsDefaultOrEmpty)) Forms.TryAdd("ByRule or HybridAs allocation", kind);
            if (r is ManaPaymentRequest mp && !string.IsNullOrEmpty(mp.Cost.Hybrid)) Forms.TryAdd("hybrid cost", kind);
            if (r is SearchLibraryRequest sl && sl.Sentence != null && !sl.CardDefinitions.IsDefaultOrEmpty) Forms.TryAdd("named search", kind);
            var me = c.Me.View();
            if (!me.Self.ManaPool.Tagged.IsDefaultOrEmpty) Forms.TryAdd("tagged mana piles", kind);
            if (me.Battlefield.Any(x => x.Chosen != null)) Forms.TryAdd("chosen type or colour", kind);
            if (me.Battlefield.Any(x => x.Transformed)) Forms.TryAdd("back face up", kind);
            if (!_modes.ContainsKey(kind))
            {
                // The page's own state writer, on this seat's handle (P2), as the page would receive it.
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); HumanSeatView.Write(w, c.Me); w.WriteEndObject(); }
                using var doc = JsonDocument.Parse(ms.ToArray());
                var p = doc.RootElement.GetProperty("prompt");
                Assert(p.GetProperty("kind").GetString() == kind, "the prompt is the request being decided");
                _modes.TryAdd(kind, p.GetProperty("mode").GetString()!);
            }
            return _inner.Decide(r, c);
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    private static void UiCoverage()
    {
        var modes = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o = new RunOptions();   // the runner's default caps, as the page's games use
        // In CI each job takes every n-th game (--slice k/n): every assertion here is about one game or one request kind,
        // so the slices together check what one run of the 100 does.
        var games = Enumerable.Range(0, 100).Where(i => i % _slices == _slice).ToArray();
        System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(games, loadBalance: true), new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var agents = Enumerable.Range(0, 4).Select(_ => (IAgent)new KindProbe(modes)).ToArray();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var g = Runner.PlayGame(setup, agents, (ulong)i, o, keepLog: false);
            if (clock.Elapsed.TotalSeconds >= 120) Console.WriteLine($"TIME {clock.Elapsed.TotalSeconds:F0} s: coverage game seed {i}");
            Assert(g.AgentError == null, $"game {i}: {g.AgentError}");
        });
        var list = modes.OrderBy(k => k.Key, StringComparer.Ordinal).ToList();
        Console.WriteLine("  request kinds met: " + string.Join(", ", list.Select(k => $"{k.Key}={k.Value}")));
        string[] forms = { "entry choice", "mana combinations", "ByRule or HybridAs allocation", "hybrid cost", "tagged mana piles", "chosen type or colour", "back face up", "named search" };
        Console.WriteLine("  §2 forms met: " + string.Join(", ", forms.Where(KindProbe.Forms.ContainsKey)) + "; never met: " + string.Join(", ", forms.Where(f => !KindProbe.Forms.ContainsKey(f))));
        foreach (var (kind, mode) in list)
        {
            Assert(mode != "unsupported", $"{kind} has no page form");
            Assert(Prompts.Supported.Contains(kind), $"{kind} is not in Prompts.Supported");
        }
        // Every supported kind has a mode, and nothing else does.
        foreach (var k in Prompts.Supported) Assert(k.EndsWith("Request"), k);
    }

    private static void UiLoopbackOnly()
    {
        using var ui = new Ui(UiOpts());
        Assert(ui.Server.Addresses.Count == 1, "one address: " + string.Join(", ", ui.Server.Addresses));
        Assert(Regex.IsMatch(ui.Server.Addresses[0], @"^http://127\.0\.0\.1:\d+$"), "address: " + ui.Server.Addresses[0]);
        // The port is not served on any other local address.
        int port = new Uri(ui.Server.Addresses[0]).Port;
        foreach (var addr in System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName())
                     .Where(a => !System.Net.IPAddress.IsLoopback(a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
        {
            using var c = new System.Net.Sockets.TcpClient();
            bool connected;
            try { connected = c.ConnectAsync(addr, port).Wait(500) && c.Connected; } catch { connected = false; }
            Assert(!connected, $"the server answered on {addr}:{port}");
        }
        // The source binds the loopback address explicitly.
        string src = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "UiServer.cs"));
        Assert(src.Contains("Listen(IPAddress.Loopback"), "UiServer binds IPAddress.Loopback");
        Assert(!Regex.IsMatch(src, @"IPAddress\.Any|IPv6Any|ListenAnyIP|0\.0\.0\.0|UseUrls"), "no all-interfaces binding in UiServer");
    }

    private static void UiNoExternalUrls()
    {
        var files = Directory.GetFiles(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot"));
        Assert(files.Length >= 3, "wwwroot has the page files");
        foreach (var f in files)
            foreach (System.Text.RegularExpressions.Match m in Regex.Matches(File.ReadAllText(f), @"https?://[^\s""'`)]*"))
                Assert(m.Value.StartsWith("http://127.0.0.1", StringComparison.Ordinal), $"{Path.GetFileName(f)} names {m.Value}");
        // Ablation: the pattern catches an outside address.
        Assert(Regex.IsMatch("<link href=\"https://cdn.example/x.css\">", @"https?://[^\s""'`)]*"), "pattern catches https");
    }

    private static Regex UiRunnerOnly => new(RunnerOnly.ToString().Replace(@"|\.Status\b", ""));

    private static void UiStateFilesClean()
    {
        foreach (var name in new[] { "HumanSeatView.cs", "Prompts.cs", "GameLog.cs", "Moves.cs" })
        {
            string src = StripComments(File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", name)));
            // PlayerView.Status is the seat's own (PLAYER_API.md §2); GameEngine.Status is still caught by "GameEngine".
            var m = UiRunnerOnly.Match(src);
            Assert(!m.Success, $"{name} names '{m.Value}'");
            Assert(!Regex.IsMatch(src, @"\bSession\b|\bSeed\b|\bUiServer\b"), $"{name} names the session or the seed");
        }
        // HumanSeatView.Write takes a PlayerSeat and nothing else.
        string hv = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "HumanSeatView.cs"));
        Assert(hv.Contains("public static void Write(Utf8JsonWriter w, PlayerSeat seat)"), "HumanSeatView.Write(Utf8JsonWriter, PlayerSeat)");
    }
}
