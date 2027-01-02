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
    /// <summary>The profile bot-v1 seats play with; null = profiles/default.json (play 0.2.0).</summary>
    public BotProfile? Profile { get; init; }
    /// <summary>Write a plain-text account of each game into <see cref="GameResult.Summary"/> (play 0.2.0).</summary>
    public bool GameSummaries { get; init; }
    /// <summary>Rotate the agent list by the game seed (play 0.2.1, ruling step 2b §3): in game seed g, seat s plays
    /// Agents[(s − g) mod seats], so the first agent sits at seat g mod seats. A game's seating depends on its seed
    /// alone, so seed-range shards join into the unsplit run.</summary>
    public bool RotateAgents { get; init; }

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
    /// <summary>
    /// Per seat (play 0.1.12, ruling PLAY-2026-12-12-repin-0.3.39 §6 item 4): refused target answers an agent followed
    /// with another target, and cancels it sent once every target was refused. Run summary only, never the record.
    /// </summary>
    public int[] TargetRetries { get; init; } = Array.Empty<int>();
    public int[] Cancels { get; init; } = Array.Empty<int>();
    public required string[] SeatAgents { get; init; }
    public string? AgentError { get; init; }
    public string? ReplayDifference { get; init; }
    /// <summary>The engine's Status.Winner (null for a draw or a capped game), as the record's `winner`.</summary>
    public int? Winner { get; init; }
    /// <summary>Role coverage of the agents that count it (bot-v1), summed over their seats; null when none does.
    /// Run summary only, never the record.</summary>
    public RoleCoverage? Coverage { get; init; }
    /// <summary>The game's plain-text account (<see cref="GameSummary"/>), when RunOptions.GameSummaries is set.</summary>
    public string? Summary { get; init; }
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

    public static IAgent[] AgentsFor(RunOptions o, int seatCount, ulong gameSeed = 0)
    {
        if (o.Agents.Count != 1 && o.Agents.Count != seatCount)
            throw new ArgumentException($"--agents needs 1 name or one per seat ({seatCount}), got {o.Agents.Count}");
        int shift = o.RotateAgents ? (int)(gameSeed % (ulong)seatCount) : 0;
        return Enumerable.Range(0, seatCount)
            .Select(i => AgentRegistry.Create(o.Agents.Count == 1 ? o.Agents[0] : o.Agents[(i - shift + seatCount) % seatCount], o.Profile)).ToArray();
    }

    /// <summary>Plays every game (on o.Parallel threads) and returns results in game-seed order.</summary>
    public static GameResult[] RunAll(Setup setup, RunOptions o)
    {
        var results = new GameResult[o.Games];
        var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Parallel) };
        System.Threading.Tasks.Parallel.For(0, o.Games, po, i =>
        {
            var agents = AgentsFor(o, setup.SeatDecks.Count, o.Seed + (ulong)i);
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
        var session = new Session(setup, agents, gameSeed, o);
        if (session.Advance() is int seat)
            throw new InvalidOperationException($"seat {seat} answers from outside the runner (HumanAgent): use a Session");
        return session.Finish(keepLog, replayOverride);
    }

    /// <summary>
    /// One game, steppable: the runner's loop. <see cref="Advance"/> lets every agent answer in turn until the game ends
    /// or a request is pending for an external seat (a <see cref="HumanAgent"/>, answered from outside through
    /// <see cref="SubmitExternal"/>, e.g. by the browser page). With no external seat, Advance plays the whole game.
    /// Not thread-safe: the caller serialises calls.
    /// </summary>
    public sealed class Session
    {
        private readonly Setup _setup;
        private readonly IAgent[] _agents;
        private readonly RunOptions _o;
        private readonly GameEngine _engine;
        private readonly AgentContext[] _ctxs;
        private readonly int _n, _turnLimit, _stepCap, _eventCap;
        private readonly int[] _rejections;
        private readonly int[] _targetRetries;
        private readonly int[] _cancels;
        private string? _endedBy;
        private int? _errorSeat;
        private string? _errorReason;
        private int _steps;

        public ulong GameSeed { get; }
        public ulong EngineSeed { get; }
        public int Seats => _n;
        /// <summary>Null while the game runs; then won · turnCap · stepCap · logCap · noDecision · agentError.</summary>
        public string? EndedBy => _endedBy;
        public IReadOnlyList<int> Rejections => _rejections;
        /// <summary>Runner side only (tests): the engine. Never handed to an agent or to the page.</summary>
        public GameEngine Engine => _engine;

        public Session(Setup setup, IAgent[] agents, ulong gameSeed, RunOptions o)
        {
            _setup = setup;
            _agents = agents;
            _o = o;
            _n = setup.SeatDecks.Count;
            if (agents.Length != _n) throw new ArgumentException($"{agents.Length} agents for {_n} seats");
            GameSeed = gameSeed;
            EngineSeed = EngineSeedBase + gameSeed;
            _engine = GameEngine.NewGame(new NewGameOptions
            {
                PlayerCount = _n,
                Decklists = setup.SeatDecks.Select(d => d.Library.ToList()).ToList(),
                Seed = EngineSeed,
                Cards = setup.Cards,
                CommandZone = setup.SeatDecks.Select(d => new List<string> { d.CommanderId }).ToList(),
                StartingLife = StartingLife,
            });
            _ctxs = new AgentContext[_n];
            for (int s = 0; s < _n; s++)
                (agents[s] as IDeckAware)?.SetDeck(setup.SeatDecks[s]);
            for (int s = 0; s < _n; s++)
                _ctxs[s] = new AgentContext(s, SplitMix64.Derive(gameSeed, s, PurposeAgentDecisions), _engine.Seat(s));
            _turnLimit = o.EngineTurnLimit(_n);
            _stepCap = o.StepCap(_n);
            _eventCap = o.EventCap(_n);
            _rejections = new int[_n];
            _targetRetries = new int[_n];
            _cancels = new int[_n];
        }

        private readonly List<GameEvent> _loopMarks = new();
        private int _scanned, _loopFrom = -1, _loopEvents;

        /// <summary>
        /// The starts and ends of repeatings (§4zh), which every player is told of. The events one of them makes do not
        /// count towards the log cap, which is there to catch a game that never ends: 10,000 rounds asked for do end.
        /// </summary>
        public IReadOnlyList<GameEvent> LoopMarks()
        {
            var log = _engine.Log;
            for (; _scanned < log.Count; _scanned++)
            {
                if (log[_scanned] is LoopProposedEvent) { _loopFrom = _scanned; _loopMarks.Add(log[_scanned]); }
                else if (log[_scanned] is LoopEndedEvent)
                {
                    if (_loopFrom >= 0) _loopEvents += _scanned - _loopFrom;
                    _loopFrom = -1;
                    _loopMarks.Add(log[_scanned]);
                }
            }
            return _loopMarks;
        }

        public bool IsExternal(int seat) => _agents[seat] is HumanAgent;

        /// <summary>
        /// Called after each agent's accepted answer inside <see cref="Advance"/> (play 0.1.10: the page's game log reads
        /// the human seat's view there). It must only read: nothing it does reaches a decision, the record or the log.
        /// </summary>
        public Action? AfterStep { get; set; }

        /// <summary>Called with a bot's seat just before it decides (play 0.8.0: the page shows who is thinking). Display only.</summary>
        public Action<int>? BeforeDecision { get; set; }

        /// <summary>The seat's own handle (P2): what an external seat's front end may read and answer through.</summary>
        public PlayerSeat SeatHandle(int seat) => _ctxs[seat].Me;

        /// <summary>
        /// Lets the agents answer until the game ends (returns null, EndedBy set) or a request is pending for an
        /// external seat (returns that seat). The end checks run before every decision, as they always have.
        /// </summary>
        public int? Advance()
        {
            while (_endedBy == null)
            {
                if (EngineAccess.IsGameOver(_engine)) { _endedBy = "won"; break; }
                if (EngineAccess.TurnNumber(_engine) > _turnLimit) { _endedBy = "turnCap"; break; }
                if (_steps >= _stepCap) { _endedBy = "stepCap"; break; }
                LoopMarks();
                if (_engine.Log.Count - _loopEvents >= _eventCap) { _endedBy = "logCap"; break; }
                // Routing: the seat PendingFor names. The agent answers through its own handle (PlayerSeat.Submit).
                var pending = EngineAccess.PendingRequest(_engine, _n);
                if (pending == null) { _endedBy = "noDecision"; break; }
                var (seat, req) = pending.Value;
                if (IsExternal(seat)) return seat;
                var agent = _agents[seat];
                BeforeDecision?.Invoke(seat);
                DecisionResponse resp;
                try { resp = agent.Decide(req, _ctxs[seat]); }
                catch (AgentFailure e)
                {
                    _endedBy = "agentError"; _errorSeat = seat; _errorReason = e.Message;
                    break;
                }

                var result = _ctxs[seat].Me.Submit(resp);
                int attempt = 0;
                while (!result.Ok)
                {
                    string reason = result.Rejection?.Reason ?? "(no reason)";
                    attempt++;
                    var next = agent.FollowUp(req, resp, reason, attempt, _ctxs[seat]);
                    if (next == null)
                    {
                        // P5: never retried, repaired or hidden by the runner.
                        _rejections[seat]++;
                        _endedBy = "agentError"; _errorSeat = seat; _errorReason = $"rejected {req.Kind}: {reason}";
                        break;
                    }
                    // §6 item 4: a refused target the agent's own rule follows up is counted for the run summary.
                    if (resp is TargetSelectionResponse or AbilityTargetsResponse)
                    {
                        if (next is CancelResponse) _cancels[seat]++;
                        else if (next is TargetSelectionResponse or AbilityTargetsResponse) _targetRetries[seat]++;
                    }
                    else if (resp is ChooseCopyTargetsResponse) _targetRetries[seat]++;
                    resp = next;
                    result = _ctxs[seat].Me.Submit(resp);
                }
                if (_endedBy != null) break;
                _steps++;
                AfterStep?.Invoke();
            }
            return null;
        }

        /// <summary>
        /// An external seat's answer, submitted once through its own handle. Accepted: one step. Rejected: counted in
        /// that seat's rejections and the game goes on (P5's human-seat paragraph): the same request is asked again.
        /// </summary>
        public SubmitResult SubmitExternal(int seat, DecisionResponse resp)
        {
            if (_endedBy != null) throw new InvalidOperationException("the game is over");
            if (!IsExternal(seat)) throw new InvalidOperationException($"seat {seat} is not external");
            var r = _ctxs[seat].Me.Submit(resp);
            if (r.Ok) _steps++; else _rejections[seat]++;
            return r;
        }

        /// <summary>The seat concedes (104.3a): GameEngine.LeavePlayer. The other seats play on (Advance).</summary>
        public void Leave(int seat)
        {
            if (_endedBy != null) throw new InvalidOperationException("the game is over");
            _engine.LeavePlayer(seat);
        }

        /// <summary>The record (and the P4 check) once the game has ended.</summary>
        public GameResult Finish(bool keepLog, Func<GameEngine, EngineAccess.ReplayOutcome>? replayOverride = null)
        {
            if (_endedBy == null) throw new InvalidOperationException("the game has not ended");
            IReadOnlyList<GameEvent> log = _engine.Log;
            // P4: one rebuild per game, by the engine (VerifyReplay). finalLife is the engine's own, from the public part
            // of a view: when the replay matches it equals the rebuilt state's, and a mismatch fails the run anyway.
            var replay = replayOverride != null ? replayOverride(_engine) : EngineAccess.Replay(_engine);
            bool replayOk = replay.Ok;
            string logDigest = LogDigest(log);

            var stats = LogStats.From(log, _n, _setup.SeatDecks.Select(d => d.CommanderId).ToArray());
            stats.FinalLife = EngineAccess.FinalSeats(_engine).Select(x => x.Life).ToArray();
            // The engine logs no GameEndedEvent: the winner is the engine's Status.Winner (null for a draw or a capped game).
            stats.Winner = EngineAccess.Winner(_engine);
            string line = Record.Write(_setup, _agents, GameSeed, EngineSeed, _o, _endedBy, stats, _errorSeat, _errorReason,
                _steps, log.Count, logDigest, replayOk, _rejections, _turnLimit, _stepCap, _eventCap);

            RoleCoverage? coverage = null;
            foreach (var a in _agents.OfType<ICoverageReporter>()) (coverage ??= new RoleCoverage()).Add(a.Coverage);
            var result = new GameResult
            {
                Seed = GameSeed, Winner = stats.Winner, Coverage = coverage, RecordLine = line, EndedBy = _endedBy, ReplayOk = replayOk, Rejections = _rejections.ToArray(),
                TargetRetries = _targetRetries.ToArray(), Cancels = _cancels.ToArray(),
                Turns = stats.Turns, Seats = _n, ReplayDifference = replay.FirstDifference,
                SeatAgents = _agents.Select(a => a.Name).ToArray(),
                AgentError = _errorReason == null ? null : $"seat {_errorSeat}: {_errorReason}",
                Log = keepLog ? log : null, Engine = keepLog ? _engine : null,
            };
            if (!_o.GameSummaries) return result;
            return new GameResult
            {
                Seed = result.Seed, RecordLine = result.RecordLine, EndedBy = result.EndedBy, Turns = result.Turns,
                Seats = result.Seats, ReplayOk = result.ReplayOk, Rejections = result.Rejections,
                TargetRetries = result.TargetRetries, Cancels = result.Cancels, SeatAgents = result.SeatAgents,
                AgentError = result.AgentError, ReplayDifference = result.ReplayDifference, Winner = result.Winner,
                Coverage = result.Coverage, Log = result.Log, Engine = result.Engine,
                Summary = GameSummary.Text(_setup, _agents, result, log, stats.FinalLife),
            };
        }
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
                    s.CombatDamageToPlayers[d.SourceController] = (int)Math.Min(1_000_000_000L, (long)s.CombatDamageToPlayers[d.SourceController] + d.Amount); break;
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
                // bot-hard's fixed number of tries per decision (play 0.21.0); no other seat has the field.
                if (agents[i] is BotHardAgent) w.WriteNumber("tries", BotHardAgent.Tries);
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
