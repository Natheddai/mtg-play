using System.Text;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay;

public sealed class RunOptions
{
    public int Games { get; init; } = 1;
    public ulong Seed { get; init; }
    public IReadOnlyList<string> Seats { get; init; } = Decks.DefaultSeats;
    public IReadOnlyList<string> Agents { get; init; } = new[] { RandomAgent.AgentName };
    /// <summary>The turn cap is per player: the game stops once the engine's turn number passes this x the seat count.</summary>
    public int MaxTurnsPerSeat { get; init; } = 60;
    /// <summary>Explicit step cap; null = the default scaled with the engine-turn limit (<see cref="StepCap"/>).</summary>
    public int? MaxSteps { get; init; }
    /// <summary>Explicit log-event cap; null = the default scaled with the engine-turn limit (<see cref="EventCap"/>).</summary>
    public int? LogCap { get; init; }
    public int Parallel { get; init; } = 1;

    /// <summary>The engine's turn number counts every player's turn, so the cap is MaxTurnsPerSeat x seats.</summary>
    public int EngineTurnLimit(int seats) => MaxTurnsPerSeat * seats;
    /// <summary>
    /// Defaults: 10,000 steps (ruling PLAY-2026-12-05-slice3: the step cap catches loops, it does not end long games)
    /// and 20,000 events per 60 engine turns, scaled by limit / 60.
    /// </summary>
    public int StepCap(int seats) => MaxSteps ?? (int)(10000L * EngineTurnLimit(seats) / 60);
    public int EventCap(int seats) => LogCap ?? (int)(20000L * EngineTurnLimit(seats) / 60);
}

/// <summary>What one game produced: the record line plus what the summary needs.</summary>
public sealed class GameResult
{
    public required ulong Seed { get; init; }
    public required string RecordLine { get; init; }   // one JSON object, no trailing newline
    public required string EndedBy { get; init; }
    public required int Turns { get; init; }            // the record's `turns`: highest turn number started
    public required int Seats { get; init; }
    public required bool ReplayOk { get; init; }
    public required int[] Rejections { get; init; }
    public required string[] SeatAgents { get; init; }
    public string? AgentError { get; init; }
    public string? ReplayDifference { get; init; }
    public IReadOnlyList<GameEvent>? Log { get; init; }  // kept only on request (tests)
    public GameEngine? Engine { get; init; }            // kept only on request (tests)
}

public static class Runner
{
    /// <summary>The engine's seed for a game = this base + the game seed. Not 0, not 40000 (the engine fuzz's).</summary>
    public const ulong EngineSeedBase = 7_000_000UL;
    /// <summary>Purpose constant of an agent's decision stream (SplitMix64.Derive).</summary>
    public const ulong PurposeAgentDecisions = 0xA6E7_0001UL;
    public const string Schema = "play-record/2";
    public const int StartingLife = 40;

    public sealed class Setup
    {
        public required IReadOnlyList<Deck> SeatDecks { get; init; }
        public required SortedDictionary<string, Deck> Decks { get; init; }
        public required CardDatabase Cards { get; init; }
    }

    public static Setup Prepare(string decksDir, IReadOnlyList<string> seats)
    {
        if (seats.Count < 2 || seats.Count > 4) throw new ArgumentException($"--seats needs 2-4 decks, got {seats.Count}");
        var decks = Decks.LoadAll(decksDir, seats);
        return new Setup
        {
            SeatDecks = seats.Select(s => decks[s]).ToList(),
            Decks = decks,
            Cards = Decks.Merge(decks.Values),
        };
    }

    public static IAgent[] AgentsFor(RunOptions o, int seatCount)
    {
        if (o.Agents.Count != 1 && o.Agents.Count != seatCount)
            throw new ArgumentException($"--agents needs 1 name or one per seat ({seatCount}), got {o.Agents.Count}");
        return Enumerable.Range(0, seatCount).Select(i => AgentRegistry.Create(o.Agents.Count == 1 ? o.Agents[0] : o.Agents[i])).ToArray();
    }

    /// <summary>Plays every game (on o.Parallel threads) and returns results in game-seed order.</summary>
    public static GameResult[] RunAll(Setup setup, RunOptions o)
    {
        var results = new GameResult[o.Games];
        var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Parallel) };
        System.Threading.Tasks.Parallel.For(0, o.Games, po, i =>
        {
            var agents = AgentsFor(o, setup.SeatDecks.Count);
            results[i] = PlayGame(setup, agents, o.Seed + (ulong)i, o, keepLog: false);
        });
        return results;
    }

    /// <summary>
    /// SHA-256 of GameSerialization.LogToJson(log) with "\r\n" normalised to "\n". Since engine 0.3.32 the log text
    /// always uses "\n"; the normalisation stays as a guard and changes nothing.
    /// </summary>
    public static string LogDigest(IReadOnlyList<GameEvent> log) =>
        Decks.Sha256Hex(GameSerialization.LogToJson(log).Replace("\r\n", "\n", StringComparison.Ordinal));

    public static GameResult PlayGame(Setup setup, IAgent[] agents, ulong gameSeed, RunOptions o, bool keepLog,
        Func<GameEngine, EngineAccess.ReplayOutcome>? replayOverride = null)
    {
        int n = setup.SeatDecks.Count;
        ulong engineSeed = EngineSeedBase + gameSeed;
        var engine = GameEngine.NewGame(new NewGameOptions
        {
            PlayerCount = n,
            Decklists = setup.SeatDecks.Select(d => d.Library.ToList()).ToList(),
            Seed = engineSeed,
            Cards = setup.Cards,
            CommandZone = setup.SeatDecks.Select(d => new List<string> { d.CommanderId }).ToList(),
            StartingLife = StartingLife,
        });

        var ctxs = new AgentContext[n];
        for (int s = 0; s < n; s++)
            ctxs[s] = new AgentContext(s, SplitMix64.Derive(gameSeed, s, PurposeAgentDecisions), engine.Seat(s));

        int turnLimit = o.EngineTurnLimit(n), stepCap = o.StepCap(n), eventCap = o.EventCap(n);
        var rejections = new int[n];
        string? endedBy = null;
        int? errorSeat = null;
        string? errorReason = null;
        int steps = 0;

        while (true)
        {
            if (EngineAccess.IsGameOver(engine)) { endedBy = "won"; break; }
            if (EngineAccess.TurnNumber(engine) > turnLimit) { endedBy = "turnCap"; break; }
            if (steps >= stepCap) { endedBy = "stepCap"; break; }
            if (engine.Log.Count >= eventCap) { endedBy = "logCap"; break; }
            // Routing: the seat PendingFor names. The agent answers through its own handle (PlayerSeat.Submit).
            var pending = EngineAccess.PendingRequest(engine, n);
            if (pending == null) { endedBy = "noDecision"; break; }
            var (seat, req) = pending.Value;
            var agent = agents[seat];
            DecisionResponse resp;
            try { resp = agent.Decide(req, ctxs[seat]); }
            catch (AgentFailure e)
            {
                endedBy = "agentError"; errorSeat = seat; errorReason = e.Message;
                break;
            }

            var result = ctxs[seat].Me.Submit(resp);
            int attempt = 0;
            while (!result.Ok)
            {
                string reason = result.Rejection?.Reason ?? "(no reason)";
                attempt++;
                var next = agent.FollowUp(req, resp, reason, attempt, ctxs[seat]);
                if (next == null)
                {
                    // P5: never retried, repaired or hidden by the runner.
                    rejections[seat]++;
                    endedBy = "agentError"; errorSeat = seat; errorReason = $"rejected {req.Kind}: {reason}";
                    break;
                }
                resp = next;
                result = ctxs[seat].Me.Submit(resp);
            }
            if (endedBy != null) break;
            steps++;
        }

        IReadOnlyList<GameEvent> log = engine.Log;
        // P4: one rebuild per game, by the engine (VerifyReplay). finalLife is the engine's own, from the public part
        // of a view: when the replay matches it equals the rebuilt state's, and a mismatch fails the run anyway.
        var replay = replayOverride != null ? replayOverride(engine) : EngineAccess.Replay(engine);
        bool replayOk = replay.Ok;
        string logDigest = LogDigest(log);

        var stats = LogStats.From(log, n, setup.SeatDecks.Select(d => d.CommanderId).ToArray());
        stats.FinalLife = EngineAccess.FinalSeats(engine).Select(x => x.Life).ToArray();
        // The engine logs no GameEndedEvent: the winner is the engine's Status.Winner (null for a draw or a capped game).
        stats.Winner = EngineAccess.Winner(engine);
        string line = Record.Write(setup, agents, gameSeed, engineSeed, o, endedBy!, stats, errorSeat, errorReason,
            steps, log.Count, logDigest, replayOk, rejections, turnLimit, stepCap, eventCap);

        return new GameResult
        {
            Seed = gameSeed, RecordLine = line, EndedBy = endedBy!, ReplayOk = replayOk, Rejections = rejections,
            Turns = stats.Turns, Seats = n, ReplayDifference = replay.FirstDifference,
            SeatAgents = agents.Select(a => a.Name).ToArray(),
            AgentError = errorReason == null ? null : $"seat {errorSeat}: {errorReason}",
            Log = keepLog ? log : null, Engine = keepLog ? engine : null,
        };
    }
}

/// <summary>Game length in turns per player, for summary.json.</summary>
public static class GameLength
{
    public const int SlowLine = 25;

    /// <summary>The engine's turn number divided by the seats, rounded up.</summary>
    public static int PerPlayer(int engineTurns, int seats) => (engineTurns + seats - 1) / seats;

    /// <summary>Nearest-rank median and 95th percentile (integers, no interpolation) and the count past the slow line.</summary>
    public static (int Median, int P95, int PastSlowLine) Summarize(IEnumerable<int> turnsPerPlayer)
    {
        var a = turnsPerPlayer.OrderBy(x => x).ToArray();
        if (a.Length == 0) return (0, 0, 0);
        int Rank(int pct) => a[Math.Max(0, (pct * a.Length + 99) / 100 - 1)];
        return (Rank(50), Rank(95), a.Count(x => x > SlowLine));
    }
}

/// <summary>Per-seat facts counted from the game log only (never from the agents).</summary>
public sealed class LogStats
{
    public int? Winner;   // set by the runner from Status.Winner, not from the log
    public int Turns;
    public int[] FinalLife = Array.Empty<int>();
    public bool[] Eliminated = Array.Empty<bool>();
    public int?[] EliminatedOnTurn = Array.Empty<int?>();
    public int[] CommanderCast = Array.Empty<int>();
    public int[] CommanderDied = Array.Empty<int>();
    public int[] SpellsCast = Array.Empty<int>();
    public int[] AttackersDeclared = Array.Empty<int>();
    public int[] CombatDamageToPlayers = Array.Empty<int>();

    /// <summary>
    /// commanderCast: SpellCastEvent by the seat of its commander's definition (copies are not casts).
    /// commanderDied: the seat's own commander (not a token, not a copy) moving from the battlefield to the
    /// graveyard. spellsCast: SpellCastEvent by the seat. attackersDeclared: attackers in the seat's
    /// AttackersDeclaredEvents. combatDamageToPlayers: combat DamageDealtEvent amounts to a player, by the source's
    /// controller. finalLife is set by the runner from the engine's view (EngineAccess.FinalSeats): damage
    /// changes life without a LifeChangedEvent, and recomputing life here would be rules logic. eliminated: PlayerLostEvent or
    /// PlayerLeftEvent; eliminatedOnTurn: the turn number of the latest TurnStartedEvent before it.
    /// </summary>
    public static LogStats From(IReadOnlyList<GameEvent> log, int n, string[] commanderIds)
    {
        var s = new LogStats
        {
            Eliminated = new bool[n],
            EliminatedOnTurn = new int?[n], CommanderCast = new int[n], CommanderDied = new int[n], SpellsCast = new int[n],
            AttackersDeclared = new int[n], CombatDamageToPlayers = new int[n],
        };
        int turn = 0;
        foreach (var e in log)
        {
            switch (e)
            {
                case TurnStartedEvent t: turn = t.TurnNumber; s.Turns = Math.Max(s.Turns, t.TurnNumber); break;
                case SpellCastEvent c:
                    s.SpellsCast[c.Controller]++;
                    if (c.DefinitionId == commanderIds[c.Controller]) s.CommanderCast[c.Controller]++;
                    break;
                case AttackersDeclaredEvent a: s.AttackersDeclared[a.AttackingPlayer] += a.Assignments.Length; break;
                case DamageDealtEvent d when d.IsCombat && d.RecipientPlayerIndex != null:
                    s.CombatDamageToPlayers[d.SourceController] += d.Amount; break;
                case ObjectMovedZoneEvent m when m.FromZone == Zone.Battlefield && m.NewObject.Zone == Zone.Graveyard:
                {
                    var o = m.NewObject;
                    if (!o.IsToken && !o.IsCopy && o.OwnerIndex >= 0 && o.OwnerIndex < n && o.DefinitionId == commanderIds[o.OwnerIndex])
                        s.CommanderDied[o.OwnerIndex]++;
                    break;
                }
                case PlayerLostEvent pl: Eliminate(s, pl.PlayerIndex, turn); break;
                case PlayerLeftEvent pf: Eliminate(s, pf.PlayerIndex, turn); break;
            }
        }
        return s;
    }

    private static void Eliminate(LogStats s, int p, int turn)
    {
        if (s.Eliminated[p]) return;
        s.Eliminated[p] = true;
        s.EliminatedOnTurn[p] = turn;
    }
}

/// <summary>
/// The play-record/1 writer. Key order is fixed by this code and documented in docs/RECORD.md; integers only,
/// no floats, no time, no machine name, no path (P6).
/// </summary>
public static class Record
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

    public static string Write(Runner.Setup setup, IAgent[] agents, ulong seed, ulong engineSeed, RunOptions o,
        string endedBy, LogStats st, int? errorSeat, string? errorReason, int steps, int events, string logDigest,
        bool replayOk, int[] rejections, int turnLimit, int stepCap, int eventCap)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("schema", Runner.Schema);
            w.WriteString("engine", EngineVersion.Current);
            w.WriteStartObject("decks");
            foreach (var d in setup.SeatDecks.Select(d => d.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal))
                w.WriteString(d, setup.Decks[d].Sha256);
            w.WriteEndObject();
            w.WriteNumber("seed", seed);
            w.WriteNumber("engineSeed", engineSeed);
            w.WriteStartObject("caps");
            w.WriteNumber("turnsPerSeat", o.MaxTurnsPerSeat);
            w.WriteNumber("engineTurns", turnLimit);
            w.WriteNumber("steps", stepCap);
            w.WriteNumber("events", eventCap);
            w.WriteEndObject();
            w.WriteString("endedBy", endedBy);
            if (st.Winner is int win) w.WriteNumber("winner", win); else w.WriteNull("winner");
            if (errorSeat is int es)
            {
                w.WriteStartObject("agentError");
                w.WriteNumber("seat", es);
                w.WriteString("reason", errorReason);
                w.WriteEndObject();
            }
            else w.WriteNull("agentError");
            w.WriteNumber("turns", st.Turns);
            w.WriteNumber("steps", steps);
            w.WriteNumber("events", events);
            w.WriteString("logDigest", logDigest);
            w.WriteBoolean("replayOk", replayOk);
            w.WriteStartArray("seats");
            for (int i = 0; i < agents.Length; i++)
            {
                w.WriteStartObject();
                w.WriteNumber("seat", i);
                w.WriteString("deck", setup.SeatDecks[i].Name);
                w.WriteString("agent", agents[i].Name);
                w.WriteString("agentVersion", agents[i].Version);
                if (agents[i].Profile is string pr) w.WriteString("profile", pr); else w.WriteNull("profile");
                w.WriteNumber("finalLife", st.FinalLife[i]);
                w.WriteBoolean("eliminated", st.Eliminated[i]);
                if (st.EliminatedOnTurn[i] is int t) w.WriteNumber("eliminatedOnTurn", t); else w.WriteNull("eliminatedOnTurn");
                w.WriteNumber("commanderCast", st.CommanderCast[i]);
                w.WriteNumber("commanderDied", st.CommanderDied[i]);
                w.WriteNumber("spellsCast", st.SpellsCast[i]);
                w.WriteNumber("attackersDeclared", st.AttackersDeclared[i]);
                w.WriteNumber("combatDamageToPlayers", st.CombatDamageToPlayers[i]);
                w.WriteNumber("rejections", rejections[i]);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The records file: one line per game in game-seed order, each ending in "\n". UTF-8, no BOM.</summary>
    public static byte[] FileBytes(IEnumerable<GameResult> results)
    {
        var sb = new StringBuilder();
        foreach (var r in results) sb.Append(r.RecordLine).Append('\n');
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }
}
