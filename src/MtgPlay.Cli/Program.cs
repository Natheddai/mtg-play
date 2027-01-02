using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MtgPlay;

namespace MtgPlay.Cli;

public static class Program
{
    private const string Usage =
        "usage: run --games N --seed S [--seats a,b,c,d] [--agents random-1|random-2|bot-v1,...] [--max-turns-per-seat 60]\n" +
        "           [--max-steps N] [--log-cap N] [--parallel P] [--decks DIR] --out records.jsonl [--summary summary.json]\n" +
        "           [--profile profiles/X.json] [--game-summaries DIR] [--rotate-agents]\n" +
        "--profile: the bot-v1 profile (default profiles/default.json). --game-summaries: one game-<seed>.txt per game.\n" +
        "--rotate-agents: in game seed g the agent list is rotated so its first agent sits at seat g mod seats.\n" +
        "The turn cap is per player: the game stops once the engine's turn number passes N x seats. --max-steps and --log-cap\n" +
        "default to 10000 and 20000 scaled by (N x seats) / 60. Game i uses game seed S+i; the engine seed is 7000000+S+i. Exit 0 only if every game replays and no agent erred.\n" +
        "       agents: prints the agent names --agents takes, one per line (the workflows check their inputs against it).\n" +
        "       join --out records.jsonl --summary summary.json SHARD_SUMMARY.json... : joins seed-range shards (each shard's\n" +
        "            records.jsonl next to its summary) into one run's records and win rates; exit 1 on a gap or a duplicate seed.";

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help") { Console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
        if (args[0] == "agents") { foreach (var n in AgentRegistry.Known) Console.WriteLine(n); return 0; }
        if (args[0] != "run" && args[0] != "join") { Console.Error.WriteLine($"unknown command '{args[0]}'\n{Usage}"); return 2; }
        try { return args[0] == "join" ? Join(args.Skip(1).ToArray()) : Run(args.Skip(1).ToArray()); }
        catch (ArgumentException e) { Console.Error.WriteLine($"error: {e.Message}\n{Usage}"); return 2; }
        catch (DeckError e) { Console.Error.WriteLine($"deck error: {e.Message}"); return 2; }
    }

    private static BotProfile LoadProfile(string path)
    {
        try { return BotProfile.Load(path); }
        catch (Exception e) when (e is FormatException or IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new ArgumentException($"--profile {path}: {e.Message}"); }
    }

    private static int Run(string[] a)
    {
        var kv = new Dictionary<string, string>(StringComparer.Ordinal);
        bool rotate = false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] is "--help" or "-h") { Console.WriteLine(Usage); return 0; }
            if (a[i] == "--rotate-agents") { rotate = true; continue; }
            if (!a[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= a.Length)
                throw new ArgumentException($"bad argument '{a[i]}'");
            kv[a[i]] = a[++i];
        }
        string Need(string k) => kv.TryGetValue(k, out var v) ? v : throw new ArgumentException($"{k} is required");
        int Int(string k, int def) => kv.TryGetValue(k, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : def;
        string[] List(string k, string[] def) => kv.TryGetValue(k, out var v) ? v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : def;

        var known = new HashSet<string> { "--games", "--seed", "--seats", "--agents", "--max-turns-per-seat", "--max-steps", "--log-cap", "--parallel", "--out", "--summary", "--decks", "--profile", "--game-summaries" };
        foreach (var k in kv.Keys) if (!known.Contains(k)) throw new ArgumentException($"unknown option {k}");

        var o = new RunOptions
        {
            Games = int.Parse(Need("--games"), CultureInfo.InvariantCulture),
            Seed = ulong.Parse(Need("--seed"), CultureInfo.InvariantCulture),
            Seats = List("--seats", Decks.DefaultSeats),
            Agents = List("--agents", new[] { RandomAgent.AgentName }),
            MaxTurnsPerSeat = Int("--max-turns-per-seat", 60),
            MaxSteps = kv.ContainsKey("--max-steps") ? Int("--max-steps", 0) : null,
            LogCap = kv.ContainsKey("--log-cap") ? Int("--log-cap", 0) : null,
            Parallel = Int("--parallel", 1),
            Profile = kv.TryGetValue("--profile", out var pp) ? LoadProfile(pp) : null,
            GameSummaries = kv.ContainsKey("--game-summaries"),
            RotateAgents = rotate,
        };
        if (o.Games < 1) throw new ArgumentException("--games must be >= 1");
        if (o.MaxTurnsPerSeat < 1) throw new ArgumentException("--max-turns-per-seat must be >= 1");
        string outPath = Need("--out");
        string? summaryPath = kv.TryGetValue("--summary", out var sp) ? sp : null;
        string decksDir = kv.TryGetValue("--decks", out var dd) ? dd : Path.Combine(Decks.FindRepoRoot(), "decks");

        var setup = Runner.Prepare(decksDir, o.Seats);
        Runner.AgentsFor(o, setup.SeatDecks.Count); // validate names before playing

        var sw = Stopwatch.StartNew();
        var results = Runner.RunAll(setup, o);
        // bot-hard's time per searched decision, printed only (records and the summary hold no timings, P6).
        if (BotHardAgent.Timings.Count > 0)
        {
            var ms = BotHardAgent.Timings.OrderBy(x => x).ToList();
            int At(int per1000) => ms[(int)((ms.Count - 1L) * per1000 / 1000)];
            Console.WriteLine($"bot-hard decisions: {ms.Count}, ms median {At(500)}, p90 {At(900)}, p99 {At(990)}, max {ms[^1]}, over 3000 ms: {ms.Count(x => x > 3000)}");
        }
        sw.Stop();

        byte[] file = Record.FileBytes(results);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllBytes(outPath, file);
        string sha = Decks.Sha256Hex(file);

        var ended = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in new[] { "won", "turnCap", "stepCap", "logCap", "noDecision", "agentError" }) ended[e] = 0;
        foreach (var r in results) ended[r.EndedBy]++;
        int replayFailures = results.Count(r => !r.ReplayOk);
        var rejByAgent = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in results)
            for (int s = 0; s < r.SeatAgents.Length; s++)
                rejByAgent[r.SeatAgents[s]] = (rejByAgent.TryGetValue(r.SeatAgents[s], out var c) ? c : 0) + r.Rejections[s];
        // play-summary/3 (0.1.12, §6 item 4): refused targets followed by another target, and cancels, per agent.
        var retryByAgent = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var cancelByAgent = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in results)
            for (int s = 0; s < r.SeatAgents.Length; s++)
            {
                retryByAgent[r.SeatAgents[s]] = (retryByAgent.TryGetValue(r.SeatAgents[s], out var c) ? c : 0) + (s < r.TargetRetries.Length ? r.TargetRetries[s] : 0);
                cancelByAgent[r.SeatAgents[s]] = (cancelByAgent.TryGetValue(r.SeatAgents[s], out var k) ? k : 0) + (s < r.Cancels.Length ? r.Cancels[s] : 0);
            }

        // Game length in turns per player: the record's `turns` divided by the seats, rounded up. Nearest-rank
        // percentiles (integers, no interpolation) over every game, capped ones included.
        const int SlowLine = GameLength.SlowLine;
        var (median, p95, slow) = GameLength.Summarize(results.Select(r => GameLength.PerPlayer(r.Turns, r.Seats)));
        double secs = sw.Elapsed.TotalSeconds;
        double gps = secs > 0 ? results.Length / secs : 0;

        Console.WriteLine($"games {results.Length}  endedBy {string.Join(" ", ended.Select(x => $"{x.Key}={x.Value}"))}");
        Console.WriteLine($"game length (turns per player) median {median}  p95 {p95}  past {SlowLine}: {slow} of {results.Length}");
        Console.WriteLine($"replay failures {replayFailures}  rejections {string.Join(" ", rejByAgent.Select(x => $"{x.Key}={x.Value}"))}");
        Console.WriteLine($"refused targets retried {string.Join(" ", retryByAgent.Select(x => $"{x.Key}={x.Value}"))}  cancels {string.Join(" ", cancelByAgent.Select(x => $"{x.Key}={x.Value}"))}");
        foreach (var r in results.Where(r => r.AgentError != null).Take(10)) Console.WriteLine($"agentError seed {r.Seed}: {r.AgentError}");
        foreach (var r in results.Where(r => !r.ReplayOk).Take(10)) Console.WriteLine($"replay mismatch seed {r.Seed}: {r.ReplayDifference}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"wall {secs:F2}s  games/s {gps:F2}  parallel {o.Parallel}  cores {Environment.ProcessorCount}"));
        var cov = new RoleCoverage();
        bool anyCov = false;
        foreach (var r in results) if (r.Coverage != null) { cov.Add(r.Coverage); anyCov = true; }
        if (anyCov)
            Console.WriteLine($"role coverage: abilities offered {cov.ActivationsOffered}, without a role {cov.ActivationsWithoutRole}" +
                (cov.MissingKeys.Count > 0 ? $" ({string.Join(" ", cov.MissingKeys)})" : "") +
                $"; target requests for default-role cards {cov.SpellTargetRequests}" +
                (cov.SpellTargetKeys.Count > 0 ? $" ({string.Join(" ", cov.SpellTargetKeys)})" : ""));
        var prev = PreviewNumbers(results);
        if (anyCov)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"previews per game mean {prev.Mean:F1} max {prev.Max} (total {prev.Total}, combat decisions {prev.Decisions}, unknown {prev.Unknown}); flags {(prev.Flags.Count == 0 ? "none" : string.Join(" ", prev.Flags.Select(x => $"{x.Key}={x.Value}")))}"));
        var wins = RunStats.Wins(RunStats.Lines(file));
        foreach (var l in wins) Console.WriteLine(RunStats.Format(l));
        if (kv.TryGetValue("--game-summaries", out var gsDir))
        {
            Directory.CreateDirectory(gsDir);
            foreach (var r in results)
                File.WriteAllBytes(Path.Combine(gsDir, string.Create(CultureInfo.InvariantCulture, $"game-{r.Seed}.txt")), Encoding.UTF8.GetBytes(r.Summary!));
        }
        Console.WriteLine($"records.jsonl sha256 {sha}");

        if (summaryPath != null)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "play-summary/4");
                w.WriteNumber("games", results.Length);
                w.WriteNumber("seed", o.Seed);
                w.WriteString("seats", string.Join(",", o.Seats));
                w.WriteString("agents", string.Join(",", o.Agents));
                w.WriteStartObject("endedBy");
                foreach (var x in ended) w.WriteNumber(x.Key, x.Value);
                w.WriteEndObject();
                w.WriteNumber("maxTurnsPerSeat", o.MaxTurnsPerSeat);
                w.WriteStartObject("gameLengthTurnsPerPlayer");
                w.WriteNumber("median", median);
                w.WriteNumber("p95", p95);
                w.WriteNumber("slowLine", SlowLine);
                w.WriteNumber("gamesPastSlowLine", slow);
                w.WriteEndObject();
                w.WriteNumber("cappedGames", ended["turnCap"] + ended["stepCap"] + ended["logCap"]);
                w.WriteNumber("replayFailures", replayFailures);
                w.WriteNumber("agentErrors", ended["agentError"]);
                w.WriteStartObject("rejections");
                foreach (var x in rejByAgent) w.WriteNumber(x.Key, x.Value);
                w.WriteEndObject();
                w.WriteStartObject("targetRetries");
                foreach (var x in retryByAgent) w.WriteNumber(x.Key, x.Value);
                w.WriteEndObject();
                w.WriteStartObject("cancels");
                foreach (var x in cancelByAgent) w.WriteNumber(x.Key, x.Value);
                w.WriteEndObject();
                w.WriteString("recordsSha256", sha);
                w.WriteNumber("firstSeed", o.Seed);
                RunStats.WriteJson(w, wins);
                WritePreviews(w, prev);
                w.WriteNumber("wallSeconds", Math.Round(secs, 3));
                w.WriteNumber("gamesPerSecond", Math.Round(gps, 3));
                w.WriteNumber("parallel", o.Parallel);
                w.WriteNumber("processorCount", Environment.ProcessorCount);
                w.WriteNumber("gamesPerSecondPerThread", Math.Round(gps / Math.Max(1, Math.Min(o.Parallel, Environment.ProcessorCount)), 3));
                w.WriteEndObject();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(summaryPath))!);
            File.WriteAllBytes(summaryPath, ms.ToArray());
        }
        return replayFailures == 0 && ended["agentError"] == 0 ? 0 : 1;
    }

    private sealed record Previews(long Total, int Max, double Mean, int Decisions, int Unknown, int Games, SortedDictionary<string, int> Flags);

    /// <summary>Preview calls per game (bot v1's PreviewCombat and PreviewBlocks; ruling step 2b §3 speed numbers).</summary>
    private static Previews PreviewNumbers(GameResult[] results)
    {
        var flags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long total = 0; int max = 0, dec = 0, unk = 0;
        foreach (var r in results)
        {
            int calls = r.Coverage?.PreviewCalls ?? 0;
            total += calls; max = Math.Max(max, calls);
            dec += r.Coverage?.CombatDecisions ?? 0; unk += r.Coverage?.PreviewUnknown ?? 0;
            if (r.Coverage != null) foreach (var (k, v) in r.Coverage.PreviewFlags) flags[k] = flags.TryGetValue(k, out var c) ? c + v : v;
        }
        return new Previews(total, max, results.Length == 0 ? 0 : (double)total / results.Length, dec, unk, results.Length, flags);
    }

    private static void WritePreviews(Utf8JsonWriter w, Previews p)
    {
        w.WriteStartObject("previews");
        w.WriteNumber("games", p.Games);
        w.WriteNumber("total", p.Total);
        w.WriteNumber("maxPerGame", p.Max);
        w.WriteNumber("meanPerGame", Math.Round(p.Mean, 2));
        w.WriteNumber("combatDecisions", p.Decisions);
        w.WriteNumber("unknown", p.Unknown);
        w.WriteStartObject("flags");
        foreach (var x in p.Flags) w.WriteNumber(x.Key, x.Value);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>
    /// join (ruling step 2b §3): the shards' records, ordered by seed with no gap and no seed twice, give one run's
    /// records; win rates are read from them as for one run; preview numbers and wall time add up from the shards'
    /// summaries (max: the largest shard max; games per second: games over the summed wall time of the shards).
    /// </summary>
    private static int Join(string[] a)
    {
        string? outPath = null, summaryPath = null;
        var shardSummaries = new List<string>();
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--out" && i + 1 < a.Length) outPath = a[++i];
            else if (a[i] == "--summary" && i + 1 < a.Length) summaryPath = a[++i];
            else if (a[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unknown option {a[i]}");
            else shardSummaries.Add(a[i]);
        }
        if (outPath == null || summaryPath == null || shardSummaries.Count == 0) throw new ArgumentException("join needs --out, --summary and at least one shard summary");
        var shards = new List<byte[]>();
        long total = 0; int max = 0, dec = 0, unk = 0, games = 0; double wall = 0;
        var flags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var sp in shardSummaries.OrderBy(x => x, StringComparer.Ordinal))
        {
            byte[] recs = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sp))!, "records.jsonl"));
            using var doc = JsonDocument.Parse(File.ReadAllBytes(sp));
            var root = doc.RootElement;
            if (root.GetProperty("recordsSha256").GetString() != Decks.Sha256Hex(recs))
                throw new InvalidDataException($"{sp}: records.jsonl does not match the summary's recordsSha256");
            shards.Add(recs);
            var pv = root.GetProperty("previews");
            games += pv.GetProperty("games").GetInt32();
            total += pv.GetProperty("total").GetInt64();
            max = Math.Max(max, pv.GetProperty("maxPerGame").GetInt32());
            dec += pv.GetProperty("combatDecisions").GetInt32();
            unk += pv.GetProperty("unknown").GetInt32();
            foreach (var f in pv.GetProperty("flags").EnumerateObject()) flags[f.Name] = (flags.TryGetValue(f.Name, out var c) ? c : 0) + f.Value.GetInt32();
            wall += root.GetProperty("wallSeconds").GetDouble();
        }
        byte[] file = RunStats.Join(shards);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllBytes(outPath, file);
        string sha = Decks.Sha256Hex(file);
        var lines = RunStats.Lines(file).ToList();
        var wins = RunStats.Wins(lines);
        var prev = new Previews(total, max, games == 0 ? 0 : (double)total / games, dec, unk, games, flags);
        var ended = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int replayFailures = 0;
        foreach (var l in lines)
        {
            using var d = JsonDocument.Parse(l);
            string e = d.RootElement.GetProperty("endedBy").GetString()!;
            ended[e] = (ended.TryGetValue(e, out var c) ? c : 0) + 1;
            if (!d.RootElement.GetProperty("replayOk").GetBoolean()) replayFailures++;
        }
        Console.WriteLine($"joined {shardSummaries.Count} shards: {lines.Count} games  endedBy {string.Join(" ", ended.Select(x => $"{x.Key}={x.Value}"))}  replay failures {replayFailures}");
        foreach (var l in wins) Console.WriteLine(RunStats.Format(l));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"previews per game mean {prev.Mean:F1} max {prev.Max} (total {prev.Total}, combat decisions {prev.Decisions}, unknown {prev.Unknown}); flags {(prev.Flags.Count == 0 ? "none" : string.Join(" ", prev.Flags.Select(x => $"{x.Key}={x.Value}")))}"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"shard wall {wall:F0}s summed, games/s per shard-second {(wall > 0 ? games / wall : 0):F3}"));
        Console.WriteLine($"records.jsonl sha256 {sha}");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("schema", "play-join/1");
            w.WriteNumber("games", lines.Count);
            w.WriteNumber("shards", shardSummaries.Count);
            w.WriteStartObject("endedBy");
            foreach (var x in ended) w.WriteNumber(x.Key, x.Value);
            w.WriteEndObject();
            w.WriteNumber("replayFailures", replayFailures);
            w.WriteString("recordsSha256", sha);
            RunStats.WriteJson(w, wins);
            WritePreviews(w, prev);
            w.WriteNumber("shardWallSecondsSummed", Math.Round(wall, 3));
            w.WriteEndObject();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(summaryPath))!);
        File.WriteAllBytes(summaryPath, ms.ToArray());
        return replayFailures == 0 && !ended.ContainsKey("agentError") ? 0 : 1;
    }
}
