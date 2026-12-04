# Invariants (Reference)

The full text of each hard rule listed in `CLAUDE.md`, with the tests that pin it. Headings must equal the Hard-rules
lines of `CLAUDE.md` exactly (`tools/docs-lint.py` checks this). Test names are the `PASS`/`FAIL` lines printed by
`dotnet run --project src/MtgPlay.Tests`.

## P1 — The engine is a binary, never source.
mtg-play uses the engine only as the vendored `engine/<version>/MtgEngine.dll`, copied byte-for-byte from a
`relay/` folder of `Natheddai/mtg-reviewer` with its `SHA256SUMS` and `SOURCE.txt`, and referenced by file from
`src/MtgPlay/MtgPlay.csproj`. Never the engine's source, its tests, or its repository. Only public members are used;
no reflection into non-public members (no `System.Reflection`, `BindingFlags`, `UnsafeAccessor`). The engine
checker files of the relay (`MtgEngine.Tests.*`) are not vendored. Re-pinning means a new `engine/<version>/` folder
from a relay folder a ruling names, and the old one removed in the same change.

Tests: `P1 engine: vendored MtgEngine.dll matches its SHA256SUMS line` · `P1 engine: loaded version equals the pinned
folder` · `P1/P7 source: no reflection, no packages, no package sources`.

## P2 — An agent sees only what the engine gives its seat.
An agent decides from its own pending request and, through `AgentContext`, from what its own seat could see at a real
table: never an opponent's hand or any library order. Until the engine ships its player surface (`PlayerView`), the one
adapter `src/MtgPlay/EngineAccess.cs` is the only file in the repo allowed to touch `GameState`. Agent-visible reads it
offers: the seat's own mana pool; the cost of an offered cast (`Costs.CastTotal` / `Costs.SpellTotal`) and whether the
cast needs targets; whether any battlefield permanent has ward; whether a battlefield creature has menace; how many
targets a card definition requires. (The last three are public table information that random-1's ward guard, menace
retry and copy rule need; the ruling named only the pool and the cast cost, so they are listed in the slice-1 report
for the reviewer.) Runner-side reads (game over, turn number, replay check, life totals of the rebuilt state) live in
the same file and are not reachable through `AgentContext`. When `PlayerView` ships, this file is what changes.

Tests: `P2 source: only EngineAccess.cs touches GameState`.

## P3 — A game is reproducible from its inputs, on every operating system.
The same engine version, deck files, seeds, caps and agent versions give the same bytes, on Windows and Linux, at any
`--parallel`. No clock, no unseeded randomness, no `System.Random`, no hash-ordered iteration in anything that reaches
a decision or a record, no dependence on thread scheduling, culture-invariant formatting (`InvariantGlobalization`).
All randomness is `SplitMix64` (`src/MtgPlay/SplitMix64.cs`); an agent's stream for a game is
`SplitMix64.Derive(gameSeed, seat, purpose)`, so one seat's draws never shift another's. Probabilities are integers
(`NextInt(100) < p`), never floats. Game `i` of a run uses game seed `S + i`; the engine seed is `7000000 + S + i`.
Every file is checked out byte-for-byte (`.gitattributes`: `* -text`).

Tests: `P3 prng: SplitMix64 known vectors` · `P3 prng: NextInt bounds, Permutation and Subset shapes` ·
`P3 prng: derived streams differ per seat and per purpose, and repeat per inputs` · `P5 random-1: 100 games, …; P=1
equals P=4` · `P6 records: golden seeds 0-2 byte-for-byte`. CI: the `cross-os` job fails unless the Windows and
Linux `records.jsonl` of the same run are byte-identical.

## P4 — Every game is replayed from its log and must match.
After every game the runner rebuilds the state with `GameEngine.RebuildFromLog(log)` and compares it with the engine's
final state by `GameSerialization.StatesEqual`. The result is the record's `replayOk`. A rebuild that throws counts as
a mismatch. Any `replayOk: false` makes the run exit non-zero.

Tests: `P4 replay: a tampered log fails the replay check (ablation), the untampered one passes` (one combat damage
event changed by one: the rebuild succeeds and `StatesEqual` is false) · `P5 random-1: 100 games, …`.

## P5 — An illegal answer is the agent's bug, recorded and never hidden.
The runner submits each answer once. If the engine rejects it, the runner never retries, repairs or hides it: the
seat's `rejections` counter goes up, the record's `agentError` keeps the seat and the first rejection reason, and the
game ends `endedBy: "agentError"`. The one exception is a follow-up the agent's own written decision rule defines
(random-1's menace rule on blocks: up to 5 added blockers, then no blocks), which is part of that one decision and
lives in the agent (`IAgent.FollowUp`), not the runner. A request kind an agent has no rule for ends the game
`agentError` with the kind's name; agents never guess. Any `agentError` makes the run exit non-zero.

Tests: `P5 runner: an illegal answer ends the game agentError and is counted` · `P5 runner: an unknown request kind
ends the game agentError naming the kind` · `random-1: a request kind it has no rule for fails by name` ·
`random-1: menace follow-up edges` · `P5 random-1: 100 games, every seat 0 rejections, every game replays; P=1 equals
P=4`.

## P6 — Records are data: byte-stable, versioned, and free of timings.
`records.jsonl` holds one `play-record/1` object per game, in game-seed order, keys in the fixed order of
`docs/RECORD.md`, UTF-8 without BOM, `\n` line ends, integers only. No wall-clock time, no machine name, no path.
Timings live only in `summary.json`, which is not a record. A schema change bumps `schema` and is a design change
(written walkthrough first). The golden `tests/golden/records-seed0-2.jsonl` is regenerated only with
`dotnet run --project src/MtgPlay.Tests -c Release -- --regen-golden`, with the reason stated in the commit message.

Tests: `P6 records: schema, key order, integers only, no timings` · `P6 records: golden seeds 0-2 byte-for-byte`.

## P7 — No packages and no network without a ruling.
No NuGet package (no `PackageReference` anywhere) and no network at build, test or run time. `nuget.config` clears
every package source, so a restore that would need one fails. Only the .NET 8 SDK and the vendored engine binary.
Adding a package needs a ruling.

Tests: `P1/P7 source: no reflection, no packages, no package sources`. CI builds with the cleared sources on both
operating systems.
