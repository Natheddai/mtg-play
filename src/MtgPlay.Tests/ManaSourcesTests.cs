using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// PlayerApi 1.1.0's ManaSourcesRequest (CR 601.2g, 605.3a; ruling PLAY-2026-12-10-repin-0.3.34 §2-3): the bots answer
/// the engine's suggestion, and the page answers through "Tap for me" or clicked sources. The playtest scenario
/// (Basilisk Collar onto Dáin with Dwarven Mauler out and an empty pool) is played through the page's HTTP surface.
/// </summary>
public static partial class Program
{
    private static void ManaSourcesTests()
    {
        Test("1.1.0 random-1, random-2: ManaSourcesRequest is answered with the engine's Suggested, no draws", BotsAnswerSuggested);
        Test("1.1.0 page: ManaSourcesRequest has a page form (mode sources, cost, pool, suggested, one option per way of tapping)", PageSourcesForm);
        Test("1.1.0 page: Collar onto Dáin with Mauler out and an empty pool: Dáin offered, ManaSourcesRequest asked, Tap for me equips; a cast paid by clicked sources; replays", CollarOntoDainThroughPage);
        Test("1.1.0 P4: a random-1 game that meets ManaSourcesRequest replays from its log", BotGameMeetsSources);
    }

    private static ManaSourcesRequest SampleSources() => new(7, 0, ManaCost.Parse("{2}"),
        new ManaPool(0, 0, 0, 0, 0, 0), ImmutableArray.Create(
            new ManaSourceOption(11, PriorityActionType.ActivateManaAbility, 0, null, new ManaPool(0, 0, 0, 1, 0, 0)),
            new ManaSourceOption(12, PriorityActionType.ActivateManaAbility, 0, null, new ManaPool(1, 0, 0, 0, 0, 0)),
            new ManaSourceOption(13, PriorityActionType.ActivateAbility, 0, ManaColor.Red, new ManaPool(0, 0, 0, 1, 0, 0)),
            new ManaSourceOption(13, PriorityActionType.ActivateAbility, 0, ManaColor.White, new ManaPool(1, 0, 0, 0, 0, 0))),
        ImmutableArray.Create(0, 1), null, 40, 1);

    private static void BotsAnswerSuggested()
    {
        var r = SampleSources();
        foreach (var a in new IAgent[] { new RandomAgent(), new Random2Agent() })
        {
            var ans = a.Decide(r, new AgentContext(0, new SplitMix64(1), null!)) as ManaSourcesResponse;
            Assert(ans != null, a.Name + ": a ManaSourcesResponse");
            Assert(ans!.Chosen.SequenceEqual(r.Suggested), a.Name + ": Suggested as is");
            Eq(ans.RequestId, 7, a.Name + " request id");
        }
    }

    private static void PageSourcesForm()
    {
        var r = SampleSources();
        Eq(Prompts.ModeOf(r), "sources", "mode");
        Assert(Prompts.Supported.Contains(nameof(ManaSourcesRequest)), "supported");
        Eq(Prompts.OptionCount(r), 4, "options");
        var ok = Prompts.Answer(r, 7, new[] { 2, 0 }, Array.Empty<int[]>(), out var err) as ManaSourcesResponse;
        Assert(ok != null && err == null && ok.Chosen.SequenceEqual(new[] { 2, 0 }), "clicked sources go as indices: " + err);
        Assert(Prompts.Answer(r, 7, new[] { 2, 3 }, Array.Empty<int[]>(), out err) == null && err != null, "two ways of tapping one permanent refused by the page server");
        Assert(Prompts.Answer(r, 7, new[] { 4 }, Array.Empty<int[]>(), out err) == null, "an index outside the options refused");
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("case \"ManaSourcesRequest\"") && js.Contains("\"Tap for me\"") && js.Contains("function toggleSource("), "app.js has the sources prompt");
    }

    // ---------------------------------------------------------------- the playtest scenario through the page

    private const string Collar = "basilisk_collar", Mauler = "dwarven_mauler", DainId = "dain_of_the_ancient_halls";

    /// <summary>
    /// Seat 0 (dain) draws only Mountains, Plains, Basilisk Collars and Dwarven Maulers (shuffled by the engine as usual);
    /// the other seats draw only their own basic lands, so nothing removes the board. A test setup, runner side.
    /// </summary>
    private static Runner.Setup CollarBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        var lib0 = Enumerable.Repeat("mountain", 25).Concat(Enumerable.Repeat("plains", 25))
            .Concat(Enumerable.Repeat(Collar, 24)).Concat(Enumerable.Repeat(Mauler, 25)).ToList();
        decks[0] = WithLibrary(decks[0], lib0);
        for (int i = 1; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    private static List<JsonElement> Mine(JsonElement view, string def) => view.GetProperty("battlefield").EnumerateArray()
        .Where(p => p.GetProperty("controller").GetInt32() == 0 && p.GetProperty("def").GetString() == def).Select(p => p.Clone()).ToList();

    /// <summary>
    /// The scripted player for the scenario: play a land; equip a Collar onto Dáin once Dáin and a Mauler are out (empty
    /// pool, two untapped lands); else cast Dáin, a Mauler or a Collar the engine marks affordable; else pass. Casts
    /// with a short pool meet ManaSourcesRequest (CR 601.2g). Returns the pick, or null for "the clicker's first option".
    /// </summary>
    private static int[]? CollarPick(JsonElement view, JsonElement prompt)
    {
        if (prompt.GetProperty("kind").GetString() != nameof(PriorityActionRequest)) return null;
        var opts = prompt.GetProperty("options").EnumerateArray().ToList();
        int? Find(string action, string? def = null) => opts.Where(o => o.GetProperty("action").GetString() == action
            && (def == null || o.GetProperty("def").GetString() == def)
            && (action == "Pass" || o.GetProperty("payable").GetBoolean() || o.GetProperty("affordable").GetBoolean()))
            .Select(o => (int?)o.GetProperty("i").GetInt32()).FirstOrDefault();
        if (Find("PlayLand") is int land) return new[] { land };
        var dain = Mine(view, DainId);
        var collars = Mine(view, Collar);
        bool equipped = dain.Count > 0 && dain[0].GetProperty("attachedHere").GetArrayLength() > 0;
        int untapped = Mine(view, "mountain").Concat(Mine(view, "plains")).Count(l => !l.GetProperty("tapped").GetBoolean());
        if (dain.Count > 0 && Mine(view, Mauler).Count > 0 && !equipped && untapped >= 2 && view.GetProperty("step").GetString() == "Main1"
            && Find("ActivateAbility", Collar) is int eq) return new[] { eq };
        if (dain.Count == 0 && Find("CastSpell", DainId) is int cd) return new[] { cd };
        if (Mine(view, Mauler).Count == 0 && Find("CastSpell", Mauler) is int cm) return new[] { cm };
        if (collars.Count == 0 && Find("CastSpell", Collar) is int cc) return new[] { cc };
        return Find("Pass") is int pass ? new[] { pass } : null;
    }

    /// <summary>The clicked sources: from the last option back, one per permanent, until pool + chosen pays the cost.</summary>
    private static int[] ClickSources(JsonElement prompt)
    {
        string cost = prompt.GetProperty("cost").GetString()!;
        var need = new Dictionary<string, int> { ["W"] = 0, ["U"] = 0, ["B"] = 0, ["R"] = 0, ["G"] = 0, ["C"] = 0 };
        int generic = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(cost, @"\{(\w+)\}"))
            if (int.TryParse(m.Groups[1].Value, out int n)) generic += n; else need[m.Groups[1].Value]++;
        var have = new Dictionary<string, int>();
        foreach (var p in prompt.GetProperty("pool").EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) have[p.Name] = p.Value.GetInt32();   // 0.1.11: the pool also lists its piles
        bool Pays() => need.All(k => have[k.Key] >= k.Value) && have.Values.Sum() - need.Values.Sum() >= generic;
        var opts = prompt.GetProperty("options").EnumerateArray().Reverse().ToList();
        var pick = new List<int>();
        var used = new HashSet<int>();
        // Coloured needs first, then anything.
        foreach (bool colouredOnly in new[] { true, false })
            foreach (var o in opts)
            {
                if (Pays()) break;
                int oid = o.GetProperty("oid").GetInt32();
                if (used.Contains(oid)) continue;
                var made = o.GetProperty("produced").EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => p.Name, p => p.Value.GetInt32());
                if (colouredOnly && !made.Any(m => m.Value > 0 && need[m.Key] > have[m.Key])) continue;
                used.Add(oid); pick.Add(o.GetProperty("i").GetInt32());
                foreach (var m in made) have[m.Key] += m.Value;
            }
        return pick.ToArray();
    }

    /// <summary>
    /// Drives the page with <see cref="CollarPick"/> until the equip's ManaSourcesRequest. Returns the server with that
    /// request pending (the caller answers or screenshots it), and how many cast ManaSourcesRequests were answered
    /// through clicked sources (the first one) and through Tap for me (the rest).
    /// </summary>
    internal static (int Clicked, int TapForMe, bool DainOffered, bool MaulerOffered) DriveToCollarSources(Func<JsonElement, JsonElement, bool> stopAt,
        UiServerHandle ui)
    {
        int clicked = 0, tapForMe = 0;
        bool dainOffered = false, maulerOffered = false;
        for (int n = 0; n < 20000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            Assert(root.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null, "the game ended before the Collar equip");
            var view = root.GetProperty("view");
            var prompt = view.GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "nothing asked of the human seat");
            string kind = prompt.GetProperty("kind").GetString()!;
            int rid = prompt.GetProperty("requestId").GetInt32();
            if (kind == nameof(AbilityTargetsRequest) && prompt.TryGetProperty("source", out var src)
                && Mine(view, Collar).Any(c => c.GetProperty("oid").GetInt32() == src.GetProperty("oid").GetInt32()))
            {
                var opts = prompt.GetProperty("options").EnumerateArray().ToList();
                int? dain = null;
                foreach (var o in opts)
                {
                    var t = o.GetProperty("target");
                    if (!t.TryGetProperty("oid", out var toid)) continue;
                    string? def = view.GetProperty("battlefield").EnumerateArray().Where(p => p.GetProperty("oid").GetInt32() == toid.GetInt32())
                        .Select(p => p.GetProperty("def").GetString()).FirstOrDefault();
                    if (def == DainId) { dain = o.GetProperty("i").GetInt32(); dainOffered = true; }
                    if (def == Mauler) maulerOffered = true;
                }
                Assert(dain != null, "Equip on Basilisk Collar does not offer Dáin (601.2c): " + prompt);
                Assert(ui.Answer(rid, new[] { dain!.Value }), "Dáin chosen");
                continue;
            }
            if (kind == nameof(ManaSourcesRequest))
            {
                if (stopAt(view, prompt)) return (clicked, tapForMe, dainOffered, maulerOffered);
                // A cast's request: the first through clicked sources, the rest through Tap for me.
                int[] pick;
                if (clicked == 0) { pick = ClickSources(prompt); clicked++; }
                else { pick = prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray(); tapForMe++; }
                Assert(ui.Answer(rid, pick), "sources answer accepted");
                continue;
            }
            var mine = CollarPick(view, prompt);
            if (mine != null) Assert(ui.Answer(rid, mine), "scripted answer accepted");
            else
            {
                var (pk, pairs) = Prompts.FirstOption(prompt);
                Assert(ui.Answer(rid, pk, pairs), "first option accepted");
            }
        }
        throw new Exception("no Collar equip in 20,000 answers");
    }

    /// <summary>The test's handle on a running page server: state and answers over HTTP, as the page posts them.</summary>
    internal sealed class UiServerHandle : IDisposable
    {
        private readonly Ui _ui;
        public UiServerHandle(Func<Runner.Setup, Runner.Setup> transform) { _ui = new Ui(UiOpts(transform: transform)); }
        public string Url => _ui.Server.Url;
        public string State() => _ui.State();
        public void New(string deck, int seed) => _ui.Post("/api/new", new { deck, seed });
        public bool Answer(int rid, int[] pick, int[][]? pairs = null) =>
            _ui.Post("/api/answer", new { requestId = rid, pick, pairs = pairs ?? Array.Empty<int[]>() }).GetProperty("ok").GetBoolean();
        public string? LastRecordLine => _ui.Server.LastRecordLine;
        public bool Stopped(TimeSpan t) => _ui.Server.WaitForShutdownAsync().Wait(t);
        public int PlayOut() => Program.PlayOut(_ui);
        public void Dispose() => _ui.Dispose();
    }

    internal static bool IsEquipSources(JsonElement view, JsonElement prompt) =>
        prompt.TryGetProperty("source", out var s) && Mine(view, Collar).Any(c => c.GetProperty("oid").GetInt32() == s.GetProperty("oid").GetInt32());

    internal const int CollarSeed = 0;

    private static void CollarOntoDainThroughPage()
    {
        using var ui = new UiServerHandle(CollarBoard);
        ui.New("dain", CollarSeed);
        var (clicked, tapForMe, dainOffered, maulerOffered) = DriveToCollarSources(IsEquipSources, ui);
        Assert(dainOffered && maulerOffered, "both Dáin and the Mauler offered as Equip targets");
        Eq(clicked, 1, "casts paid by clicked sources");
        Assert(tapForMe >= 1, "casts paid by Tap for me: " + tapForMe);
        int collarOid, dainOid;
        using (var doc = JsonDocument.Parse(ui.State()))
        {
            var view = doc.RootElement.GetProperty("view");
            var p = view.GetProperty("prompt");
            Eq(p.GetProperty("cost").GetString(), "{2}", "Equip's cost at Dáin");
            Eq(p.GetProperty("poolText").GetString(), "nothing", "the pool is empty");
            Assert(p.GetProperty("suggested").GetArrayLength() == 2, "the engine suggests two lands");
            collarOid = p.GetProperty("source").GetProperty("oid").GetInt32();
            dainOid = Mine(view, DainId)[0].GetProperty("oid").GetInt32();
            // Tap for me: the suggestion as is.
            Assert(ui.Answer(p.GetProperty("requestId").GetInt32(), p.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray()), "Tap for me accepted");
        }
        // Pass until the equip resolves (the clicker passes; the bots only play lands).
        for (int n = 0; n < 200; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var view = doc.RootElement.GetProperty("view");
            var collar = view.GetProperty("battlefield").EnumerateArray().First(x => x.GetProperty("oid").GetInt32() == collarOid);
            if (collar.GetProperty("attachedTo").ValueKind == JsonValueKind.Object)
            {
                Eq(collar.GetProperty("attachedTo").GetProperty("oid").GetInt32(), dainOid, "the Collar is on Dáin");
                Console.WriteLine($"  Collar on Dáin (seed {CollarSeed}); casts paid: {clicked} by clicked sources, {tapForMe} by Tap for me");
                ui.PlayOut();
                using var end = JsonDocument.Parse(ui.State());
                Assert(end.RootElement.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays (P4)");
                Eq(end.RootElement.GetProperty("game").GetProperty("rejections").GetInt32(), 0, "rejections");
                return;
            }
            var p = view.GetProperty("prompt");
            var (pk, pairs) = Prompts.FirstOption(p);
            if (p.GetProperty("kind").GetString() == nameof(PriorityActionRequest))
                pk = new[] { p.GetProperty("options").EnumerateArray().First(o => o.GetProperty("action").GetString() == "Pass").GetProperty("i").GetInt32() };
            Assert(ui.Answer(p.GetProperty("requestId").GetInt32(), pk, pairs), "answer accepted");
        }
        throw new Exception("the equip did not resolve");
    }

    // ---------------------------------------------------------------- a bot game that meets the request

    /// <summary>random-1, counting the ManaSourcesRequests it answers.</summary>
    private sealed class SourcesCounter : IAgent
    {
        private readonly RandomAgent _inner = new();
        public int Met;
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c) { if (r is ManaSourcesRequest) Interlocked.Increment(ref Met); return _inner.Decide(r, c); }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
    }

    /// <summary>The first seed (searched from 0 at play 0.2.1 on decks cfe9a2f (0.1.9: seed 0; 0.1.7: seed 25, which no longer meets it on decks 87975a7), the runner's default setup and caps) where random-1 meets the request; set to -1 to search again.</summary>
    internal const int SourcesBotSeed = 10;

    private static void BotGameMeetsSources()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o = new RunOptions();
        int from = SourcesBotSeed >= 0 ? SourcesBotSeed : 0, to = SourcesBotSeed >= 0 ? SourcesBotSeed + 1 : 200;
        for (int seed = from; seed < to; seed++)
        {
            var agents = Enumerable.Range(0, 4).Select(_ => new SourcesCounter()).ToArray();
            var g = Runner.PlayGame(setup, agents.Cast<IAgent>().ToArray(), (ulong)seed, o, keepLog: false);
            int met = agents.Sum(a => a.Met);
            if (met == 0) continue;
            Assert(g.AgentError == null, $"seed {seed}: {g.AgentError}");
            Assert(g.ReplayOk, $"seed {seed}: replay failed: {g.ReplayDifference}");
            Console.WriteLine($"  random-1 seed {seed}: {met} ManaSourcesRequest answered, replayOk, {g.Turns} turns");
            return;
        }
        throw new Exception($"no random-1 game in seeds {from}-{to - 1} met ManaSourcesRequest");
    }
}
