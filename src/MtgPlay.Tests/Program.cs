using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtgEngine;
using MtgPlay;

namespace MtgPlay.Tests;

/// <summary>
/// The suite: a console runner, no test framework package (P7). Prints PASS/FAIL per test and a final
/// "RESULT: N passed, M failed" line; exit code 0 only if nothing failed.
/// `--regen-golden` rewrites tests/golden/records-seed0-2.jsonl (state the reason in the commit message).
/// </summary>
public static partial class Program
{
    private static int _pass, _fail;
    /// <summary>`--only <text>`: run only the tests whose name contains it (local re-runs; CI runs everything).</summary>
    private static string? _only;
    /// <summary>`--part <name>`: one of <see cref="Parts"/>, the share of the suite one CI job runs (O-30). Every test is
    /// in exactly one part and a new test is in "rest", so none can be missed. `--slice k/n` cuts the "coverage" part's
    /// 100 games into n jobs. `--list` prints the names the other options select, without running them.</summary>
    private static string? _part;
    private static readonly string[] Parts = { "rest", "games", "bot", "menus", "coverage" };
    private static int _slice, _slices = 1;
    private static bool _list;

    private static string PartOf(string name) =>
        name.StartsWith("ui: every request kind", StringComparison.Ordinal) ? "coverage"
        : name.StartsWith("0.10.0 real games", StringComparison.Ordinal) ? "games"   // the slowest test, on its own job
        : name.StartsWith("§2.7 menus, live", StringComparison.Ordinal) ? "menus"
        : name.StartsWith("bot-v1", StringComparison.Ordinal) || name.StartsWith("finish line:", StringComparison.Ordinal) ? "bot"
        : "rest";   // HundredGames, the record schema and the goldens stay together: the later two read its records
    private static string Root = "";
    private static string DecksDir => Path.Combine(Root, "decks");
    public const string GoldenFile = "tests/golden/records-seed0-2.jsonl";
    public const string Golden2File = "tests/golden/records-random2-seed0-2.jsonl";

    public static int Main(string[] args)
    {
        Root = Decks.FindRepoRoot();
        int oi = Array.IndexOf(args, "--only");
        if (oi >= 0 && oi + 1 < args.Length) _only = args[oi + 1];
        int pi = Array.IndexOf(args, "--part"), si = Array.IndexOf(args, "--slice");
        _list = args.Contains("--list");
        if (pi >= 0)
        {
            _part = pi + 1 < args.Length ? args[pi + 1] : "";
            if (!Parts.Contains(_part)) { Console.Error.WriteLine($"--part takes one of: {string.Join(", ", Parts)}"); return 2; }
        }
        if (si >= 0)
        {
            var kn = (si + 1 < args.Length ? args[si + 1] : "").Split('/');
            if (_part != "coverage" || kn.Length != 2 || !int.TryParse(kn[0], out _slice) || !int.TryParse(kn[1], out _slices) || _slice < 0 || _slice >= _slices)
            { Console.Error.WriteLine("--slice takes k/n with 0 <= k < n, and only with --part coverage"); return 2; }
        }

        if (args.Contains("--collar-hold"))
        {
            // Screenshot aid (report only, ruling PLAY-2026-12-10-repin-0.3.34 §4): the page left at the Collar's
            // ManaSourcesRequest; prints its address and serves until stdin closes.
            using var ui = new UiServerHandle(CollarBoard);
            ui.New("dain", CollarSeed);
            DriveToCollarSources(IsEquipSources, ui);
            Console.WriteLine("HOLD " + ui.Url);
            Console.In.ReadToEnd();
            return 0;
        }

        if (args.Contains("--maul-hold"))
        {
            // Screenshot aid (report only, ruling PLAY-2026-12-10-deck-refresh-0.3.35 §3): the page left at Maul of the
            // Skyclaves' target prompt; prints its address and serves until stdin closes.
            using var ui = new UiServerHandle(MaulBoard);
            ui.New("dain", MaulSeed);
            DriveMaul(ui, stopAtMaul: true);
            Console.WriteLine("HOLD " + ui.Url);
            Console.In.ReadToEnd();
            return 0;
        }

        if (args.Contains("--regen-golden"))
        {
            File.WriteAllBytes(Path.Combine(Root, GoldenFile), GoldenRun(RandomAgent.AgentName));
            File.WriteAllBytes(Path.Combine(Root, Golden2File), GoldenRun(Random2Agent.AgentName));
            Console.WriteLine($"wrote {GoldenFile} and {Golden2File}");
            return 0;
        }

        Test("P1 engine: vendored engine files match their SHA256SUMS lines", EngineSum);
        Test("P1 engine: loaded version equals the pinned folder", EnginePin);
        Test("decks: vendored deck files match SHA256SUMS", DeckSums);
        Test("P3 prng: SplitMix64 known vectors", PrngVectors);
        Test("P3 prng: NextInt bounds, Permutation and Subset shapes", PrngShapes);
        Test("P3 prng: derived streams differ per seat and per purpose, and repeat per inputs", DerivedStreams);
        Test("decks: stand-in rule on all four decks (counts, colours, alternation)", StandIns);
        Test("decks: a not-supported commander errors naming the deck", UnsupportedCommander);
        Test("decks: Adventure lines match their card", Adventures);
        Test("decks: merged card database holds every deck's cards", MergedDb);
        Test("random-1, random-2: a scripted request of each kind gets a legal-shaped answer", ScriptedTable);
        Test("random-1: menace follow-up edges", MenaceEdges);
        Test("random-1: candidates exclude every action that is not payable now", Random1PayableOnly);
        Test("random-2: a scripted mana plan is followed step by step, with no draws", Random2FollowsPlan);
        Test("random-2: mana abilities are never candidates on their own", Random2NoLooseMana);
        Test("random-1: a request kind it has no rule for fails by name", UnknownKindDirect);
        Test("P5 runner: an unknown request kind ends the game agentError naming the kind", UnknownKindGame);
        Test("P5 runner: an illegal answer ends the game agentError and is counted", IllegalAnswer);
        Test("caps: the turn cap is per seat, steps and events scale with it, and the record states them", CapScaling);
        Test("game length: turns per player, nearest-rank median and p95, count past 25", GameLengthStats);
        Test("P4 replay: a tampered log fails the replay check (ablation), the untampered one passes", ReplayAblation);
        Test("records: counts from the log agree with the engine's final state", CountsAgree);
        Test("P5 random-2: 100 games, every seat 0 rejections, every game replays, no mana ability outside a plan; P=1 equals P=4", HundredGames);
        Test("P6 records: schema, key order, integers only, no timings", RecordSchema);
        Test("P6 records: golden seeds 0-2 byte-for-byte (random-1 and random-2)", Golden);
        Test("P2 source: an agent has no path to GameEngine", AgentHasNoEngine);
        Test("P1/P7 source: no reflection, no packages, no package sources", NoReflectionNoPackages);
        UiTests();
        Ui2Tests();
        RepinTests();
        TreasureTests();
        BotV1Tests();
        BotHardTests();
        ManaSourcesTests();
        EquipAttachTests();
        ScreenBTests();
        ScreenCTests();
        CardPickerTests();
        SpeedTests();
        TriggerTargetTests();
        P6Tests();
        BugReportTests();
        VerifyFixTests();
        RepinNewRequestTests();
        SixteenCardsTests();
        FinishedDecksTests();
        CrownStackTests();
        OrderTests();
        QuietStopTests();
        WindowTests();
        ArtTests();
        ResolveTests();
        LoopTests();

        if (_list) return 0;
        Console.WriteLine($"RESULT: {_pass} passed, {_fail} failed");
        return _fail == 0 && (_part == null || _pass > 0) ? 0 : 1;
    }

    private static void Test(string name, Action body)
    {
        if (_only != null && !name.Contains(_only, StringComparison.Ordinal)) return;
        if (_part != null && PartOf(name) != _part) return;
        if (_list) { Console.WriteLine(name); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { body(); _pass++; Console.WriteLine($"PASS {name}"); }
        catch (Exception e) { _fail++; Console.WriteLine($"FAIL {name}: {e.GetType().Name}: {e.Message}"); }
        if (clock.Elapsed.TotalSeconds >= 30) Console.WriteLine($"TIME {clock.Elapsed.TotalSeconds:F0} s: {name}");
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }
    private static void Eq<T>(T a, T b, string what) { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{what}: got {a}, expected {b}"); }

    private static Dictionary<string, string> ReadSums(string path) =>
        File.ReadAllLines(path).Where(l => l.Length > 0)
            .Select(l => l.Split("  ", 2)).ToDictionary(p => p[1], p => p[0]);

    // ---------------- vendored inputs ----------------

    private static void EngineSum()
    {
        var dirs = Directory.GetDirectories(Path.Combine(Root, "engine"));
        Eq(dirs.Length, 1, "engine/ version folders");
        var sums = ReadSums(Path.Combine(dirs[0], "SHA256SUMS"));
        // Every vendored file except the sums and SOURCE.txt is listed and matches; the relay's other files
        // (README.md, MtgEngine.deps.json) are listed but not vendored.
        var vendored = Directory.GetFiles(dirs[0]).Select(Path.GetFileName).Where(f => f is not ("SHA256SUMS" or "SOURCE.txt")).ToList();
        Assert(vendored.Contains("MtgEngine.dll") && vendored.Contains("PLAYER_API.md"), "MtgEngine.dll and PLAYER_API.md vendored: " + string.Join(",", vendored));
        foreach (var f in vendored)
        {
            Assert(sums.ContainsKey(f!), $"{f} is not in SHA256SUMS");
            Eq(Decks.Sha256Hex(File.ReadAllBytes(Path.Combine(dirs[0], f!))), sums[f!], $"{f} sha256");
        }
    }

    private static void EnginePin()
    {
        string folder = Path.GetFileName(Directory.GetDirectories(Path.Combine(Root, "engine"))[0]);
        Eq(EngineVersion.Current, folder, "EngineVersion.Current");
    }

    private static void DeckSums()
    {
        var sums = ReadSums(Path.Combine(DecksDir, "SHA256SUMS"));
        // The relay's sums list the deck files; some relays also list SOURCE.txt, which is then checked too.
        Eq(string.Join(" ", sums.Keys.Where(k => k != "SOURCE.txt").OrderBy(k => k, StringComparer.Ordinal)), "dain.json frodo.json slow_samurai.json vrondiss.json", "deck sums");
        foreach (var (file, sha) in sums)
            Eq(Decks.Sha256Hex(File.ReadAllBytes(Path.Combine(DecksDir, file))), sha, file);
    }

    // ---------------- PRNG ----------------

    private static void PrngVectors()
    {
        // Reference values computed independently (Python) from the SplitMix64 definition.
        var cases = new (ulong seed, ulong[] outs)[]
        {
            (0UL, new[] { 0xe220a8397b1dcdafUL, 0x6e789e6aa1b965f4UL, 0x06c45d188009454fUL }),
            (1234567UL, new[] { 0x599ed017fb08fc85UL, 0x2c73f08458540fa5UL, 0x883ebce5a3f27c77UL }),
            (7000000UL, new[] { 0x1a60bd1994a3abe6UL, 0xb97d2eb8c2629830UL, 0xf0a0e5f653a3dc5fUL }),
        };
        foreach (var (seed, outs) in cases)
        {
            var r = new SplitMix64(seed);
            foreach (var o in outs) Eq(r.NextU64(), o, $"seed {seed}");
        }
    }

    private static void PrngShapes()
    {
        var r = new SplitMix64(42);
        var seen = new int[7];
        for (int i = 0; i < 7000; i++) seen[r.NextInt(7)]++;
        Assert(seen.All(c => c > 800 && c < 1200), "NextInt(7) roughly uniform: " + string.Join(",", seen));
        Eq(r.NextInt(1), 0, "NextInt(1)");
        var items = Enumerable.Range(0, 20).ToArray();
        var perm = r.Permutation(items);
        Assert(perm.OrderBy(x => x).SequenceEqual(items), "permutation holds each item once");
        var sub = r.Subset(items, 5);
        Eq(sub.Length, 5, "subset size");
        Assert(sub.Distinct().Count() == 5 && sub.All(items.Contains), "subset distinct members");
        Eq(r.Subset(items, 0).Length, 0, "empty subset");
    }

    private static void DerivedStreams()
    {
        var firsts = new HashSet<ulong>();
        for (int seat = 0; seat < 4; seat++)
            foreach (ulong purpose in new[] { Runner.PurposeAgentDecisions, 1UL, 2UL })
                Assert(firsts.Add(SplitMix64.Derive(5, seat, purpose).NextU64()), $"stream (seat {seat}, purpose {purpose}) collides");
        Assert(SplitMix64.Derive(5, 0, 1).NextU64() != SplitMix64.Derive(6, 0, 1).NextU64(), "differs per game seed");
        Eq(SplitMix64.Derive(5, 2, 9).NextU64(), SplitMix64.Derive(5, 2, 9).NextU64(), "same inputs, same stream");
    }

    // ---------------- decks ----------------

    private static void StandIns()
    {
        var expected = new Dictionary<string, (int standIns, string[] basics)>
        {
            ["dain"] = (2, new[] { "plains", "mountain" }),      // colorIdentity W,R; the two "bands with other" lands
            ["frodo"] = (0, new[] { "plains" }),                 // 4dacf87: 76 of 76
            ["slow_samurai"] = (0, new[] { "plains" }),
            ["vrondiss"] = (0, new[] { "mountain", "forest" }),  // colorIdentity R,G
        };
        foreach (var (name, (count, basics)) in expected)
        {
            var d = Decks.Load(Path.Combine(DecksDir, name + ".json"));
            Eq(d.Library.Count, 99, $"{name} library");
            Eq(d.StandIns.Count, count, $"{name} stand-in copies");
            for (int k = 0; k < d.StandIns.Count; k++)
                Eq(d.StandIns[k], basics[k % basics.Length], $"{name} stand-in #{k}");
            Assert(!d.Library.Contains(d.CommanderId), $"{name}: commander not in the 99");
        }
        // Raw-file cross-check: the stand-ins equal the non-supported copies (commander excluded).
        foreach (var name in expected.Keys)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(DecksDir, name + ".json")));
            int ns = doc.RootElement.GetProperty("list").EnumerateArray()
                .Where(l => l.GetProperty("status").GetString() != "supported").Sum(l => l.GetProperty("count").GetInt32());
            Eq(ns, expected[name].standIns, $"{name} non-supported copies in the raw file");
        }
    }

    private static void UnsupportedCommander()
    {
        string json = File.ReadAllText(Path.Combine(DecksDir, "frodo.json"));
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        foreach (var line in node["list"]!.AsArray())
            if (line!["name"]!.GetValue<string>() == node["commander"]!.GetValue<string>()) line["status"] = "residue";
        try
        {
            Decks.Parse("frodo", Encoding.UTF8.GetBytes(node.ToJsonString()));
            throw new Exception("no error raised");
        }
        catch (DeckError e) { Assert(e.Message.Contains("frodo") && e.Message.Contains("not supported"), "message: " + e.Message); }
    }

    private static void Adventures()
    {
        Eq(Decks.CardKey("Bofur, Reliable Guardian // Concerted Care"), "Bofur, Reliable Guardian", "CardKey");
        Eq(Decks.CardKey("Plains"), "Plains", "CardKey plain");
        var d = Decks.Load(Path.Combine(DecksDir, "dain.json"));
        Assert(d.Library.Contains("bofur_reliable_guardian"), "Bofur // Concerted Care in the library as bofur_reliable_guardian");
        Assert(d.Library.Contains("gloin_the_mighty"), "Glóin // Easy Pickings in the library as gloin_the_mighty");
    }

    private static void MergedDb()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        foreach (var d in setup.SeatDecks)
            foreach (var id in d.Library.Append(d.CommanderId))
                Assert(setup.Cards.TryGet(id, out _), $"{d.Name}: {id} missing from the merged database");
    }

    // ---------------- random-1 ----------------

    private sealed class Probe
    {
        public required GameEngine Engine;
        public required AgentContext Ctx;
    }

    private static Probe NewProbe(ulong seed)
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var engine = GameEngine.NewGame(new NewGameOptions
        {
            PlayerCount = 4, Decklists = setup.SeatDecks.Select(d => d.Library.ToList()).ToList(), Seed = seed,
            Cards = setup.Cards, CommandZone = setup.SeatDecks.Select(d => new List<string> { d.CommanderId }).ToList(),
            StartingLife = 40,
        });
        return new Probe { Engine = engine, Ctx = new AgentContext(0, new SplitMix64(seed), engine.Seat(0)) };
    }

    private static void ScriptedTable()
    {
        ScriptedTableFor(new RandomAgent());
        ScriptedTableFor(new Random2Agent());
    }

    private static void ScriptedTableFor(IAgent a)
    {
        var p = NewProbe(11);
        var ctx = p.Ctx;
        var hand = ImmutableArray.Create(101, 102, 103, 104, 105, 106, 107);
        var opts = ImmutableArray.Create(new TargetOption(TargetType.Player, 1, "p1", ManaCost.Zero), new TargetOption(TargetType.Player, 2, "p2", ManaCost.Zero));
        bool InHand(ImmutableArray<int> xs, int k) => xs.Length == k && xs.Distinct().Count() == k && xs.All(hand.Contains);
        bool IsPerm(ImmutableArray<int> xs, ImmutableArray<int> of) => xs.OrderBy(x => x).SequenceEqual(of.OrderBy(x => x));

        for (int rep = 0; rep < 50; rep++)
        {
            Assert(((MulliganResponse)a.Decide(new MulliganRequest(1, 0, hand, 2), ctx)).Keep, "always keep at 2 mulligans");
            a.Decide(new MulliganRequest(1, 0, hand, 0), ctx);
            Assert(InHand(((BottomCardsResponse)a.Decide(new BottomCardsRequest(1, 0, 2, hand), ctx)).CardObjectIdsToBottom, 2), "BottomCards");
            Assert(InHand(((DiscardResponse)a.Decide(new DiscardRequest(1, 0, 3, hand), ctx)).CardObjectIdsToDiscard, 3), "Discard");

            var pri = new PriorityActionRequest(1, 0, TurnStep.Main1, true, ImmutableArray.Create(
                new AvailableAction(PriorityActionType.Pass, 0, null!, 0), new AvailableAction(PriorityActionType.PlayLand, 101, "plains", 0)));
            var pr = (PriorityActionResponse)a.Decide(pri, ctx);
            Assert(pr.Action == PriorityActionType.Pass || (pr.Action == PriorityActionType.PlayLand && pr.CardObjectId == 101), "Priority");
            var onlyPass = new PriorityActionRequest(1, 0, TurnStep.Main1, true, ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0)));
            Eq(((PriorityActionResponse)a.Decide(onlyPass, ctx)).Action, PriorityActionType.Pass, "Priority, Pass only");

            var t = ((TargetSelectionResponse)a.Decide(new TargetSelectionRequest(1, 0, 101, "x", "player", opts), ctx)).Targets;
            Assert(t.Length == 1 && opts.Any(o => o.Id == t[0].Id), "TargetSelection");
            var at = ((AbilityTargetsResponse)a.Decide(new AbilityTargetsRequest(1, 0, 5, 0, "d", opts, null), ctx)).Targets;
            Assert(at.Length == 1 && opts.Any(o => o.Id == at[0].Id), "AbilityTargets");
            Assert(((ManaPaymentResponse)a.Decide(new ManaPaymentRequest(1, 0, ManaCost.Zero, ManaPool.Empty, 101, "x"), ctx)).GenericFrom == null, "ManaPayment auto-pay");

            var three = ImmutableArray.Create(ImmutableArray.Create(1), ImmutableArray.Create(2), ImmutableArray.Create(3));
            Assert(((AbilityCostChoiceResponse)a.Decide(new AbilityCostChoiceRequest(1, 0, 5, 0, "sac", 1, three), ctx)).OptionIndex is >= 0 and < 3, "AbilityCostChoice");
            var allocs = ImmutableArray.Create(new ManaAllocation(1, 0, 0, 0, 0, 0), new ManaAllocation(0, 0, 0, 1, 0, 0));
            Assert(((AbilityManaPaymentResponse)a.Decide(new AbilityManaPaymentRequest(1, 0, 5, 0, ManaCost.Zero, ManaPool.Empty, allocs), ctx)).OptionIndex is >= 0 and < 2, "AbilityManaPayment");
            Assert(((ManaChoiceResponse)a.Decide(new ManaChoiceRequest(1, 0, 5, 0, 1, ImmutableArray.Create(ManaColor.White, ManaColor.Red)), ctx)).OptionIndex is >= 0 and < 2, "ManaChoice");

            var ids = ImmutableArray.Create(7, 8, 9);
            Assert(IsPerm(((TriggerOrderResponse)a.Decide(new TriggerOrderRequest(1, 0, ids, "d"), ctx)).OrderedTriggerIds, ids), "TriggerOrder");
            Assert(IsPerm(((ReplacementOrderResponse)a.Decide(new ReplacementOrderRequest(1, 0, 3, ids, "d"), ctx)).OrderedReplacementIds, ids), "ReplacementOrder");
            Assert(IsPerm(((OrderBlockersResponse)a.Decide(new OrderBlockersRequest(1, 0, 4, ids), ctx)).OrderedBlockerIds, ids), "OrderBlockers");

            var ct = ((ChooseCopyTargetsResponse)a.Decide(new ChooseCopyTargetsRequest(1, 0, 3, "plains", opts), ctx)).Targets;
            Assert(ct.Length == 0, "ChooseCopyTargets: a card needing no targets copies with none");

            a.Decide(new OptionalEffectRequest(1, 0, 3, 0, "d"), ctx);
            a.Decide(new CommanderZoneChoiceRequest(1, 0, 5, "903.9a", "d"), ctx);

            var lib = ImmutableArray.Create(201, 202, 203, 204, 205);
            var elig = ImmutableArray.Create(202, 204);
            var found = ((SearchLibraryResponse)a.Decide(new SearchLibraryRequest(1, 0, 3, 0, lib, elig, 0, 3, "hand"), ctx)).Found;
            Assert(found.Length <= 2 && found.Distinct().Count() == found.Length && found.All(elig.Contains), "SearchLibrary");
            var found1 = ((SearchLibraryResponse)a.Decide(new SearchLibraryRequest(1, 0, 3, 0, lib, elig, 1, 1, "hand"), ctx)).Found;
            Eq(found1.Length, 1, "SearchLibrary Min=Max=1");
            Assert(IsPerm(((ArrangeLibraryTopResponse)a.Decide(new ArrangeLibraryTopRequest(1, 0, 3, ids), ctx)).Order, ids), "ArrangeLibraryTop");
            Assert(IsPerm(((AssignFoundCardsResponse)a.Decide(new AssignFoundCardsRequest(1, 0, 3, ids, ImmutableArray.Create("hand", "battlefield", "hand")), ctx)).CardForSlot, ids), "AssignFoundCards");

            var atk = ImmutableArray.Create(new AttackerOption(50, "a", ImmutableArray.Create(1, 2)), new AttackerOption(51, "b", ImmutableArray<int>.Empty));
            var ar = ((DeclareAttackersResponse)a.Decide(new DeclareAttackersRequest(1, 0, atk), ctx)).Assignments;
            Assert(ar.All(x => x.AttackerId == 50 && (x.DefenderPlayerIndex is 1 or 2)), "DeclareAttackers: only legal attackers at legal players");
            var blk = ImmutableArray.Create(new BlockerOption(60, "c", ImmutableArray.Create(50)), new BlockerOption(61, "d", ImmutableArray<int>.Empty));
            var br = ((DeclareBlockersResponse)a.Decide(new DeclareBlockersRequest(1, 0, ImmutableArray.Create(new AttackerInfo(50, "a", 1)), blk), ctx)).Assignments;
            Assert(br.All(x => x.BlockerId == 60 && x.AttackerId == 50), "DeclareBlockers");
        }
    }

    private static void MenaceEdges()
    {
        var a = new RandomAgent();
        var ctx = NewProbe(12).Ctx;
        var req = new DeclareBlockersRequest(1, 0, ImmutableArray.Create(new AttackerInfo(50, "a", 1)),
            ImmutableArray.Create(new BlockerOption(60, "c", ImmutableArray.Create(50)), new BlockerOption(61, "d", ImmutableArray.Create(50))));
        var one = new DeclareBlockersResponse(1, 0, ImmutableArray.Create(new BlockAssignment(60, 50)));
        Assert(a.FollowUp(req, one, "blocker count", 1, ctx) == null, "a non-menace rejection has no follow-up");
        Assert(((DeclareBlockersResponse)a.FollowUp(req, one, "menace: needs two blockers", 6, ctx)!).Assignments.IsEmpty, "after 5 attempts: no blocks");
        // Object 50 is not a menace creature on this battlefield → nothing to add → no blocks.
        Assert(((DeclareBlockersResponse)a.FollowUp(req, one, "Menace", 1, ctx)!).Assignments.IsEmpty, "no identifiable menace attacker: no blocks");
        var none = new DeclareBlockersResponse(1, 0, ImmutableArray<BlockAssignment>.Empty);
        Assert(a.FollowUp(req, none, "menace", 1, ctx) == null, "no blocks already rejected: no follow-up");
        Assert(a.FollowUp(new MulliganRequest(1, 0, ImmutableArray<int>.Empty, 0), new MulliganResponse(1, 0, true), "menace", 1, ctx) == null, "other kinds: none");
    }

    private sealed record FakeRequest() : DecisionRequest(1, 0, "NotARealKind");

    private static void UnknownKindDirect()
    {
        try
        {
            new RandomAgent().Decide(new FakeRequest(), NewProbe(13).Ctx);
            throw new Exception("no error raised");
        }
        catch (UnknownRequestKind e) { Eq(e.Kind, "NotARealKind", "kind"); Assert(e.Message.Contains("NotARealKind"), "message names the kind: " + e.Message); }
    }

    /// <summary>random-1 except for one request kind, where it does something else.</summary>
    private sealed class Wrapped : IAgent
    {
        private readonly RandomAgent _inner = new();
        private readonly Func<DecisionRequest, DecisionResponse?> _override;
        public Wrapped(Func<DecisionRequest, DecisionResponse?> o) { _override = o; }
        public string Name => "test-wrapped";
        public string Version => "0";
        public string? Profile => null;
        public DecisionResponse Decide(DecisionRequest r, AgentContext c) => _override(r) ?? _inner.Decide(r, c);
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => null;
    }

    // The suite's games use the slice-1 length (15 turns per seat = 60 engine turns at four seats) to stay fast; the
    // default cap (60 per seat) is exercised by CapScaling and the CI runs.
    private static readonly RunOptions Defaults = new() { MaxTurnsPerSeat = 15 };

    private static void CapScaling()
    {
        var d = new RunOptions();
        Eq(d.MaxTurnsPerSeat, 60, "default turns per seat");
        Eq(d.EngineTurnLimit(4), 240, "four seats"); Eq(d.EngineTurnLimit(2), 120, "two seats");
        Eq(d.StepCap(4), 40000, "default steps at four seats"); Eq(d.EventCap(4), 80000, "default events at four seats");
        Eq(new RunOptions { MaxTurnsPerSeat = 15 }.StepCap(4), 10000, "steps at 15 per seat");
        Eq(new RunOptions { MaxTurnsPerSeat = 15, MaxSteps = 7 }.StepCap(4), 7, "explicit steps win");
        // A tiny cap fires: the game stops once the engine's turn number passes 2 x 4 = 8.
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o = new RunOptions { MaxTurnsPerSeat = 2 };
        var g = Runner.PlayGame(setup, Runner.AgentsFor(o, 4), 0, o, keepLog: false);
        Eq(g.EndedBy, "turnCap", "endedBy"); Eq(g.Turns, 9, "turns"); Assert(g.ReplayOk, "replays");
        Assert(g.RecordLine.Contains("\"caps\":{\"turnsPerSeat\":2,\"engineTurns\":8,\"steps\":1333,\"events\":2666}"), "caps in record: " + g.RecordLine[..300]);
    }

    private static void GameLengthStats()
    {
        Eq(GameLength.PerPlayer(61, 4), 16, "61 engine turns, 4 seats"); Eq(GameLength.PerPlayer(100, 4), 25, "exact multiple"); Eq(GameLength.PerPlayer(101, 4), 26, "rounds up");
        var (m, p, s) = GameLength.Summarize(Enumerable.Range(1, 100));
        Eq(m, 50, "median of 1..100"); Eq(p, 95, "p95 of 1..100"); Eq(s, 75, "past 25 of 1..100");
        var one = GameLength.Summarize(new[] { 30 });
        Eq(one.Median, 30, "single"); Eq(one.P95, 30, "single p95"); Eq(one.PastSlowLine, 1, "single past");
        Eq(GameLength.Summarize(new[] { 25, 25 }).PastSlowLine, 0, "25 is not past 25");
    }

    private static void UnknownKindGame()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var agents = Runner.AgentsFor(Defaults, 4);
        agents[2] = new Wrapped(r => r is MulliganRequest ? throw new UnknownRequestKind(r.Kind) : null);
        var g = Runner.PlayGame(setup, agents, 0, Defaults, keepLog: false);
        Eq(g.EndedBy, "agentError", "endedBy");
        Assert(g.AgentError!.StartsWith("seat 2:") && g.AgentError.Contains("Mulligan"), "names seat and kind: " + g.AgentError);
        Assert(g.RecordLine.Contains("\"agentError\":{\"seat\":2,"), "record names the seat");
    }

    private static void IllegalAnswer()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var agents = Runner.AgentsFor(Defaults, 4);
        agents[1] = new Wrapped(r => r is PriorityActionRequest p ? new PriorityActionResponse(p.RequestId, p.PlayerIndex, PriorityActionType.CastSpell, 987654, 0) : null);
        var g = Runner.PlayGame(setup, agents, 0, Defaults, keepLog: false);
        Eq(g.EndedBy, "agentError", "endedBy");
        Eq(g.Rejections[1], 1, "seat 1 rejections");
        Eq(g.Rejections.Sum(), 1, "total rejections");
        Assert(g.ReplayOk, "the game up to the error still replays");
        using var doc = JsonDocument.Parse(g.RecordLine);
        Eq(doc.RootElement.GetProperty("seats")[1].GetProperty("rejections").GetInt32(), 1, "record rejections");
        Eq(doc.RootElement.GetProperty("agentError").GetProperty("seat").GetInt32(), 1, "record agentError seat");
    }

    private static void ReplayAblation()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var clean = Runner.PlayGame(setup, Runner.AgentsFor(Defaults, 4), 4, Defaults, keepLog: true);
        Assert(clean.ReplayOk, "control: VerifyReplay on the untampered game passes");
        Assert(EngineAccess.Replay(clean.Engine!).Ok, "control: a second VerifyReplay passes too (read-only)");
        // Ablation: flip one event (the first combat damage to a player deals one more) and rebuild from that log.
        // The engine's own comparison must tell the two rebuilds apart, and the runner must record replayOk false.
        bool flipped = false;
        var bad = Runner.PlayGame(setup, Runner.AgentsFor(Defaults, 4), 4, Defaults, keepLog: false, replayOverride: e =>
        {
            var copy = e.Log.ToList();
            int i = copy.FindIndex(x => x is DamageDealtEvent d && d.IsCombat && d.RecipientPlayerIndex != null);
            Assert(i >= 0, "seed 4 has combat damage to a player");
            var d = (DamageDealtEvent)copy[i];
            copy[i] = d with { Amount = d.Amount + 1 };
            flipped = true;
            bool equal = GameSerialization.StatesEqual(GameEngine.RebuildFromLog(copy), GameEngine.RebuildFromLog(e.Log));
            return new EngineAccess.ReplayOutcome(equal, equal ? null : "tampered");
        });
        Assert(flipped, "tamper ran");
        Assert(!bad.ReplayOk, "a flipped event must fail the replay check");
        Assert(bad.RecordLine.Contains("\"replayOk\":false"), "the record says replayOk false");
    }

    private static void CountsAgree()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        for (ulong seed = 0; seed < 3; seed++)
        {
            var g = Runner.PlayGame(setup, Runner.AgentsFor(Defaults, 4), seed, Defaults, keepLog: true);
            var fin = EngineAccess.FinalSeats(g.Engine!);
            // Every seat's view gives the same public life totals.
            for (int v = 1; v < 4; v++)
                Assert(g.Engine!.ViewFor(v).Seats.Select(x => x.Life).SequenceEqual(fin.Select(x => x.Life)), $"seed {seed}: seat {v}'s view agrees on life");
            using var doc = JsonDocument.Parse(g.RecordLine);
            var seats = doc.RootElement.GetProperty("seats");
            for (int s = 0; s < 4; s++)
            {
                Eq(seats[s].GetProperty("finalLife").GetInt32(), fin[s].Life, $"seed {seed} seat {s} life");
                Eq(seats[s].GetProperty("eliminated").GetBoolean(), fin[s].Out, $"seed {seed} seat {s} eliminated");
            }
            int casts = g.Log!.OfType<SpellCastEvent>().Count();
            Eq(Enumerable.Range(0, 4).Sum(s => seats[s].GetProperty("spellsCast").GetInt32()), casts, "spellsCast total");
        }
    }

    private static byte[]? _hundred;
    private static readonly RunOptions R2 = new() { MaxTurnsPerSeat = 15, Agents = new[] { Random2Agent.AgentName } };

    private static void HundredGames()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o4 = new RunOptions { Games = 100, Seed = 0, Parallel = 4, MaxTurnsPerSeat = 15, Agents = R2.Agents };
        var res = Runner.RunAll(setup, o4);
        for (int i = 0; i < res.Length; i++)
        {
            Assert(res[i].Rejections.All(r => r == 0), $"seed {res[i].Seed}: rejections {string.Join(",", res[i].Rejections)}");
            Assert(res[i].AgentError == null, $"seed {res[i].Seed}: {res[i].AgentError}");
            Assert(res[i].ReplayOk, $"seed {res[i].Seed}: replay mismatch");
            Eq(res[i].Seed, (ulong)i, "records in game-seed order");
            CheckWinner(res[i].RecordLine);
        }
        _hundred = Record.FileBytes(res);
        // P = 1 over the first 10 seeds gives the same bytes as those lines of the P = 4 run.
        var p1 = Record.FileBytes(Runner.RunAll(setup, new RunOptions { Games = 10, Seed = 0, Parallel = 1, MaxTurnsPerSeat = 15, Agents = R2.Agents }));
        Assert(p1.SequenceEqual(Record.FileBytes(res.Take(10))), "P=1 and P=4 bytes differ");
        // No mana ability outside a plan, watched on the first 20 games: an off-plan activation after which the
        // seat's own pool grew (mana abilities resolve at once; a ManaChoiceRequest in between is skipped).
        int loose = 0, offPlanActivations = 0, planned = 0;
        for (ulong seed = 0; seed < 20; seed++)
        {
            var watches = Enumerable.Range(0, 4).Select(_ => new ManaWatch()).ToArray();
            var g = Runner.PlayGame(setup, watches, seed, R2, keepLog: false);
            Assert(g.AgentError == null && g.ReplayOk, $"watched seed {seed}: {g.AgentError}");
            loose += watches.Sum(w => w.Loose); offPlanActivations += watches.Sum(w => w.OffPlanActivations); planned += watches.Sum(w => w.PlansStarted);
        }
        Console.WriteLine($"  random-2 over 20 games: plans followed {planned}, off-plan ActivateAbility {offPlanActivations}, of them mana abilities {loose}");
        Assert(planned > 0, "random-2 followed no plan in 20 games");
        Eq(loose, 0, "mana abilities activated outside a plan");
        Eq(offPlanActivations, 0, "ActivateAbility outside a plan (random-2 takes one only when it needs a plan)");
    }

    /// <summary>A won game names its one seat left standing as winner; any other game has winner null.</summary>
    private static void CheckWinner(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        var alive = r.GetProperty("seats").EnumerateArray().Where(x => !x.GetProperty("eliminated").GetBoolean()).Select(x => x.GetProperty("seat").GetInt32()).ToList();
        if (r.GetProperty("endedBy").GetString() == "won")
        {
            Eq(alive.Count, 1, "won: one seat left");
            Eq(r.GetProperty("winner").GetInt32(), alive[0], "won: the winner is the seat left");
        }
        else Eq(r.GetProperty("winner").ValueKind, JsonValueKind.Null, "not won: winner null");
    }

    /// <summary>random-2 with a watcher (its own seat's view only) that counts mana abilities it activates off-plan.</summary>
    private sealed class ManaWatch : IAgent
    {
        private readonly Random2Agent _inner = new();
        private int? _poolBefore;
        public int Loose, OffPlanActivations, PlansStarted;
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => null;
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int n, AgentContext c) => _inner.FollowUp(r, x, why, n, c);
        public DecisionResponse Decide(DecisionRequest r, AgentContext c)
        {
            if (_poolBefore is int before && r is not ManaChoiceRequest)
            {
                if (c.Me.View().Self.ManaPool.Total > before) Loose++;
                _poolBefore = null;
            }
            bool was = _inner.FollowingPlan;
            var resp = _inner.Decide(r, c);
            if (!was && _inner.FollowingPlan) PlansStarted++;
            if (!was && !_inner.FollowingPlan && resp is PriorityActionResponse p)
            {
                if (p.Action == PriorityActionType.ActivateManaAbility) Loose++;
                if (p.Action == PriorityActionType.ActivateAbility) { OffPlanActivations++; _poolBefore = c.Me.View().Self.ManaPool.Total; }
            }
            return resp;
        }
    }

    private static AvailableAction Act(PriorityActionType t, int obj, string def, int ability = 0, bool payable = true, bool affordable = true,
        params ManaStep[] plan) =>
        new(t, obj, def, ability) { Payable = payable, Affordable = affordable, ManaPlan = plan.ToImmutableArray() };

    private static void Random1PayableOnly()
    {
        var a = new RandomAgent();
        var ctx = NewProbe(14).Ctx;
        var req = new PriorityActionRequest(1, 0, TurnStep.Main1, true, ImmutableArray.Create(
            Act(PriorityActionType.Pass, 0, null!),
            Act(PriorityActionType.CastSpell, 101, "x", payable: false, affordable: true, plan: new ManaStep(PriorityActionType.ActivateManaAbility, 7, 0, null)),
            Act(PriorityActionType.ActivateAbility, 102, "y", payable: false, affordable: true, plan: new ManaStep(PriorityActionType.ActivateManaAbility, 7, 0, null)),
            Act(PriorityActionType.CastSpell, 103, "z", payable: true)));
        var seen = new HashSet<int>();
        for (int i = 0; i < 300; i++)
        {
            var r = (PriorityActionResponse)a.Decide(req, ctx);
            seen.Add(r.Action == PriorityActionType.Pass ? 0 : r.CardObjectId);
        }
        Assert(seen.SetEquals(new[] { 0, 103 }), "random-1 picks only Pass or the payable cast: " + string.Join(",", seen));
    }

    private static void Random2FollowsPlan()
    {
        var plan = new[]
        {
            new ManaStep(PriorityActionType.ActivateManaAbility, 7, 0, null),
            new ManaStep(PriorityActionType.ActivateAbility, 8, 1, ManaColor.Red),
        };
        var req = new PriorityActionRequest(1, 0, TurnStep.Main1, true, ImmutableArray.Create(
            Act(PriorityActionType.Pass, 0, null!),
            Act(PriorityActionType.ActivateManaAbility, 7, "mountain"),
            Act(PriorityActionType.ActivateAbility, 8, "command_tower", 1),
            Act(PriorityActionType.CastSpell, 101, "x", payable: false, affordable: true, plan: plan)));
        bool checkedOne = false;
        for (ulong seed = 0; seed < 40; seed++)
        {
            var p = NewProbe(15);
            var a = new Random2Agent();
            var ctx = new AgentContext(0, new SplitMix64(seed), p.Ctx.Me);
            var first = (PriorityActionResponse)a.Decide(req, ctx);
            if (first.Action == PriorityActionType.Pass) { Assert(!a.FollowingPlan, "Pass starts no plan"); continue; }
            Eq(first.Action, PriorityActionType.ActivateManaAbility, $"seed {seed} step 1"); Eq(first.CardObjectId, 7, "step 1 object");
            Assert(a.FollowingPlan, "following");
            // The reference stream made the same draws as the agent's before any plan step.
            var refRng = new SplitMix64(seed);
            new Random2Agent().Decide(req, new AgentContext(0, refRng, p.Ctx.Me));
            var second = (PriorityActionResponse)a.Decide(req with { RequestId = 2 }, ctx);
            Eq(second.Action, PriorityActionType.ActivateAbility, "step 2"); Eq(second.CardObjectId, 8, "step 2 object"); Eq(second.AbilityIndex, 1, "step 2 ability");
            var choice = (ManaChoiceResponse)a.Decide(new ManaChoiceRequest(3, 0, 8, 1, 1, ImmutableArray.Create(ManaColor.White, ManaColor.Red)), ctx);
            Eq(choice.OptionIndex, 1, "the step's colour");
            var last = (PriorityActionResponse)a.Decide(req with { RequestId = 4 }, ctx);
            Eq(last.Action, PriorityActionType.CastSpell, "then the action"); Eq(last.CardObjectId, 101, "the chosen action");
            Assert(!a.FollowingPlan, "plan done");
            Eq(ctx.Rng.NextU64(), refRng.NextU64(), "no draws while following the plan");
            checkedOne = true;
        }
        Assert(checkedOne, "some seed chose the cast");

        // A plan is dropped when another request comes: the table answers it, and the next priority is decided afresh.
        for (ulong seed = 0; seed < 40; seed++)
        {
            var p = NewProbe(15);
            var a = new Random2Agent();
            var ctx = new AgentContext(0, new SplitMix64(seed), p.Ctx.Me);
            if (((PriorityActionResponse)a.Decide(req, ctx)).Action == PriorityActionType.Pass) continue;
            a.Decide(new OptionalEffectRequest(5, 0, 3, 0, "d"), ctx);
            Assert(!a.FollowingPlan, "dropped after another request kind");
            break;
        }
    }

    private static void Random2NoLooseMana()
    {
        // Never picked on their own: a mountain's ActivateManaAbility, a payable ActivateAbility (Command Tower's mana
        // ability, and also a free non-mana one: the surface cannot tell them apart), an unaffordable cast. Picked:
        // Pass, the land, the affordable cast and the equip that needs a plan (both start with their plan's step).
        var req = new PriorityActionRequest(1, 0, TurnStep.Main1, true, ImmutableArray.Create(
            Act(PriorityActionType.Pass, 0, null!),
            Act(PriorityActionType.ActivateManaAbility, 7, "mountain"),
            Act(PriorityActionType.ActivateAbility, 8, "command_tower", 0),
            Act(PriorityActionType.ActivateAbility, 9, "arid_mesa", 0),
            Act(PriorityActionType.CastSpell, 101, "x", payable: false, affordable: false),
            Act(PriorityActionType.ActivateAbility, 102, "equip", 0, payable: false, affordable: true,
                plan: new ManaStep(PriorityActionType.ActivateAbility, 8, 0, ManaColor.White)),
            Act(PriorityActionType.CastSpell, 104, "y", payable: false, affordable: true,
                plan: new ManaStep(PriorityActionType.ActivateManaAbility, 7, 0, null)),
            Act(PriorityActionType.PlayLand, 103, "plains")));
        var a = new Random2Agent();
        var ctx = NewProbe(16).Ctx;
        var firsts = new HashSet<(PriorityActionType, int)>();
        var finals = new HashSet<int>();
        for (int i = 0; i < 400; i++)
        {
            var r = (PriorityActionResponse)a.Decide(req, ctx);
            firsts.Add((r.Action, r.CardObjectId));
            while (a.FollowingPlan) r = (PriorityActionResponse)a.Decide(req, ctx);
            finals.Add(r.CardObjectId);
        }
        Assert(firsts.SetEquals(new[] { (PriorityActionType.Pass, 0), (PriorityActionType.ActivateAbility, 8), (PriorityActionType.ActivateManaAbility, 7), (PriorityActionType.PlayLand, 103) }),
            "first answers: Pass, a plan's first step (8 for 102, 7 for 104), or the land: " + string.Join(",", firsts));
        Assert(finals.SetEquals(new[] { 0, 102, 104, 103 }), "chosen actions: Pass, 102, 104, 103: " + string.Join(",", finals));
    }

    private static readonly string[] TopKeys =
        { "schema", "engine", "decks", "seed", "engineSeed", "caps", "endedBy", "winner", "agentError", "turns", "steps", "events", "logDigest", "replayOk", "seats" };
    private static readonly string[] SeatKeys =
        { "seat", "deck", "agent", "agentVersion", "profile", "finalLife", "eliminated", "eliminatedOnTurn", "commanderCast", "commanderDied", "spellsCast", "attackersDeclared", "combatDamageToPlayers", "rejections" };
    private static readonly string[] EndedBy = { "won", "turnCap", "stepCap", "logCap", "noDecision", "agentError" };

    private static void RecordSchema()
    {
        byte[] bytes = _hundred ?? Record.FileBytes(Runner.RunAll(Runner.Prepare(DecksDir, Decks.DefaultSeats), new RunOptions { Games = 3, MaxTurnsPerSeat = 15 }));
        Assert(bytes.Length > 0 && bytes[^1] == (byte)'\n', "ends with \\n");
        Assert(!bytes.Contains((byte)'\r'), "no \\r");
        Assert(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB), "no BOM");
        string text = Encoding.UTF8.GetString(bytes);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            Assert(root.EnumerateObject().Select(p => p.Name).SequenceEqual(TopKeys), "top-level key order: " + string.Join(",", root.EnumerateObject().Select(p => p.Name)));
            Eq(root.GetProperty("schema").GetString(), "play-record/2", "schema");
            Assert(EndedBy.Contains(root.GetProperty("endedBy").GetString()), "endedBy value");
            foreach (var s in root.GetProperty("seats").EnumerateArray())
                Assert(s.EnumerateObject().Select(p => p.Name).SequenceEqual(SeatKeys), "seat key order");
            AssertNoFloats(root);
            foreach (var bad in new[] { "time", "Time", "date", "host", "machine", "path", "/home", "C:\\\\" })
                Assert(!line.Contains(bad, StringComparison.Ordinal), $"record contains '{bad}'");
        }
    }

    private static void AssertNoFloats(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number: Assert(!e.GetRawText().Contains('.') && !e.GetRawText().Contains('e') && !e.GetRawText().Contains('E'), "non-integer number " + e.GetRawText()); break;
            case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) AssertNoFloats(p.Value); break;
            case JsonValueKind.Array: foreach (var x in e.EnumerateArray()) AssertNoFloats(x); break;
        }
    }

    private static byte[] GoldenRun(string agent) =>
        Record.FileBytes(Runner.RunAll(Runner.Prepare(DecksDir, Decks.DefaultSeats),
            new RunOptions { Games = 3, Seed = 0, Parallel = 1, MaxTurnsPerSeat = 15, Agents = new[] { agent } }));

    private static void Golden()
    {
        // random-1: the golden of slice 2, regenerated for engine 0.3.32 (engine, logDigest, caps.steps moved).
        CheckGolden(GoldenFile, GoldenRun(RandomAgent.AgentName), "golden-got.jsonl");
        // random-2: the first three lines of the 100-game run, and a fresh P=1 run.
        byte[] want2 = File.ReadAllBytes(Path.Combine(Root, Golden2File));
        if (_hundred != null)
        {
            byte[] first3 = Encoding.UTF8.GetBytes(string.Join("", Encoding.UTF8.GetString(_hundred).Split('\n').Take(3).Select(l => l + "\n")));
            Assert(first3.SequenceEqual(want2), "random-2 golden differs from the 100-game run's first three records");
        }
        CheckGolden(Golden2File, GoldenRun(Random2Agent.AgentName), "golden2-got.jsonl");
    }

    private static void CheckGolden(string file, byte[] got, string outName)
    {
        byte[] want = File.ReadAllBytes(Path.Combine(Root, file));
        if (!got.SequenceEqual(want))
        {
            Directory.CreateDirectory(Path.Combine(Root, "out"));
            File.WriteAllBytes(Path.Combine(Root, "out", outName), got);
            foreach (var line in DiffRecords(Encoding.UTF8.GetString(want), Encoding.UTF8.GetString(got)).Take(20)) Console.WriteLine("  diff " + line);
        }
        Assert(got.SequenceEqual(want), $"{file} differs (actual bytes in out/{outName}) (got sha {Decks.Sha256Hex(got)}, want {Decks.Sha256Hex(want)})");
    }

    /// <summary>Field-level differences between two records files (for a readable CI log).</summary>
    private static IEnumerable<string> DiffRecords(string want, string got)
    {
        var w = want.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var g = got.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length != g.Length) yield return $"line count want {w.Length} got {g.Length}";
        for (int i = 0; i < Math.Min(w.Length, g.Length); i++)
        {
            if (w[i] == g[i]) continue;
            var a = Flatten(JsonDocument.Parse(w[i]).RootElement, "");
            var b = Flatten(JsonDocument.Parse(g[i]).RootElement, "");
            foreach (var k in a.Keys.Union(b.Keys))
            {
                a.TryGetValue(k, out var x); b.TryGetValue(k, out var y);
                if (x != y) yield return $"line {i} {k}: want {x} got {y}";
            }
        }
    }

    private static Dictionary<string, string> Flatten(JsonElement e, string prefix)
    {
        var r = new Dictionary<string, string>();
        if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) foreach (var kv in Flatten(p.Value, prefix + "." + p.Name)) r[kv.Key] = kv.Value;
        else if (e.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var x in e.EnumerateArray()) foreach (var kv in Flatten(x, $"{prefix}[{i++}]")) r[kv.Key] = kv.Value; }
        else r[prefix] = e.GetRawText();
        return r;
    }

    // ---------------- source checks ----------------

    private static IEnumerable<string> SourceFiles() =>
        Directory.GetFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>Names an agent file must not contain: the engine object and its runner-only members (PLAYER_API.md §1).</summary>
    private static readonly Regex RunnerOnly = new(@"\bGameEngine\b|\bEngineAccess\b|\bGameState\b|\bViewFor\b|\bPendingFor\b|\bSubmitDecision\b|\bRebuildFromLog\b|\bVerifyReplay\b|\.Log\b|\.Status\b|\bCardDatabase\b|\bRunner\b");

    private static void AgentHasNoEngine()
    {
        // Ablation: the pattern catches each way to the engine it names.
        foreach (var bad in new[] { "GameEngine e", "EngineAccess.Replay(x)", "e.PendingFor(1)", "x.Log.Count", "e.Status.Winner", "e.ViewFor(2)" })
            Assert(RunnerOnly.IsMatch(bad), "pattern misses: " + bad);
        // AgentContext holds the seat, the agent's stream and its PlayerSeat, nothing else; PlayerSeat itself offers
        // only Seat, View, Pending, Submit and CardFacts (the engine's §1), none of which returns the engine.
        string agents = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay", "Agents.cs"));
        var ctxBody = Regex.Match(agents, @"class AgentContext\s*\{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        var members = Regex.Matches(ctxBody, @"public\s+([\w<>?]+)\s+(\w+)\s*\{").Select(m => m.Groups[1].Value + " " + m.Groups[2].Value).ToList();
        Assert(members.SequenceEqual(new[] { "int Seat", "SplitMix64 Rng", "PlayerSeat Me" }), "AgentContext members: " + string.Join(", ", members));
        // Agent files (every file defining an IAgent, and AgentContext's) name none of the runner side.
        var agentFiles = SourceFiles().Where(f => f.Contains(Path.Combine("src", "MtgPlay") + Path.DirectorySeparatorChar) &&
            Regex.IsMatch(File.ReadAllText(f), @"class \w+\s*:\s*(IAgent|RandomTable)\b|class AgentContext\b")).ToList();
        foreach (var name in new[] { "Agents.cs", "RandomAgent.cs", "Random2Agent.cs" })
            Assert(agentFiles.Any(f => Path.GetFileName(f) == name), $"{name} is checked");
        foreach (var f in agentFiles)
        {
            var m = RunnerOnly.Match(StripComments(File.ReadAllText(f)));
            Assert(!m.Success, $"{Path.GetRelativePath(Root, f)} names '{m.Value}'");
        }
        // Outside the tests, only the runner holds the engine.
        foreach (var f in SourceFiles().Where(f => !f.Contains(Path.Combine("src", "MtgPlay.Tests"))))
            if (Path.GetFileName(f) is not ("Runner.cs" or "EngineAccess.cs"))
                Assert(!Regex.IsMatch(StripComments(File.ReadAllText(f)), @"\bGameEngine\b"), $"{Path.GetRelativePath(Root, f)} names GameEngine");
    }

    private static string StripComments(string src) => Regex.Replace(src, @"//[^\n]*", "");

    private static void NoReflectionNoPackages()
    {
        foreach (var f in SourceFiles())
        {
            string src = File.ReadAllText(f);
            // Patterns are assembled so this file does not match itself.
            foreach (var pat in new[] { "System." + "Reflection", "Binding" + "Flags", "Unsafe" + "Accessor", "Get" + "Field(", "Get" + "Method(" })
                Assert(!src.Contains(pat), $"{Path.GetRelativePath(Root, f)} uses reflection ({pat})");
        }
        foreach (var f in Directory.GetFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories))
            Assert(!File.ReadAllText(f).Contains("PackageReference"), $"{Path.GetRelativePath(Root, f)} has a PackageReference");
        string cfg = File.ReadAllText(Path.Combine(Root, "nuget.config"));
        Assert(cfg.Contains("<clear />") && !cfg.Contains("<add "), "nuget.config must clear all package sources");
    }
}
