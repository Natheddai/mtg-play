# Invariants (Reference)

The full text of each hard rule listed in `CLAUDE.md`, with the tests that pin it. Headings must equal the Hard-rules
lines of `CLAUDE.md` exactly (`tools/docs-lint.py` checks this). Test names are the `PASS`/`FAIL` lines printed by
`dotnet run --project src/MtgPlay.Tests`.

## P1 — The engine is a binary, never source.
mtg-play uses the engine only as the vendored `engine/<version>/MtgEngine.dll`, copied byte-for-byte from a
`relay/` folder of `Natheddai/mtg-reviewer` with its `SHA256SUMS` and `SOURCE.txt`, and referenced by file from
`src/MtgPlay/MtgPlay.csproj`. Never the engine's source, its tests, or its repository. Only public members are used;
no reflection into non-public members (no `System.Reflection`, `BindingFlags`, `UnsafeAccessor`). Beside the DLL
the folder keeps the relay's `PLAYER_API.md` (what a player program and the runner may call); the relay's other files
(`README.md`, `MtgEngine.deps.json`: the engine has no dependencies) are listed in `SHA256SUMS` but not vendored. Re-pinning means a new `engine/<version>/` folder
from a relay folder a ruling names, and the old one removed in the same change.

Tests: `P1 engine: vendored engine files match their SHA256SUMS lines` · `P1 engine: loaded version equals the pinned
folder` · `P1/P7 source: no reflection, no packages, no package sources`.

## P2 — An agent sees only what the engine gives its seat.
An agent decides from its own pending request and from its seat's handle, the engine's `PlayerSeat`
(`GameEngine.Seat(seat)`: `View()`, `Pending()`, `Submit`, `CardFacts`; `engine/<version>/PLAYER_API.md`), and from
nothing else: never an opponent's hand or any library order. `AgentContext` holds exactly the seat number, the agent's
own random stream and that `PlayerSeat`; no `PlayerSeat` member returns the engine. The runner owns the `GameEngine`
and the loop: it routes each request with `PendingFor`, the agent's answer is submitted through that seat's
`PlayerSeat.Submit`, and the runner counts rejections (P5). `src/MtgPlay/EngineAccess.cs` keeps only the runner's
side (`Status`, `VerifyReplay`, `PendingFor`, the public part of a view for life totals) and is named by no agent file;
`Log` (the record's counts and `logDigest`) is read in `src/MtgPlay/Runner.cs`. Only `Runner.cs` and `EngineAccess.cs`
name `GameEngine` outside the tests (the runner's loop is `Runner.Session`, in `Runner.cs`). The seed never reaches an agent (PLAYER_API.md A-2).

**The human seat's page** (rulings PLAY-2026-12-05-human-seat-interface and -ui-slice1) is seat 0's agent. Everything the
page receives comes from `GET /api/state`, built by `src/MtgPlay.Ui/HumanSeatView.cs` (with the prompt and the answer
translation in `src/MtgPlay.Ui/Prompts.cs`) from seat 0's `PlayerSeat` only: `View()`, `Pending()`, and the
`CardFacts` of each definition the view or the request names. The server (`UiServer.cs`) adds only the game's id, the
seed (the human's own choice, shown to reproduce a game), the human's rejection count and last rejection reason, and
the end-of-game result, and how a repeating started and ended (PLAYER_API.md §4zh; `Runner.cs` picks those two
public events out of `Log`). Every object id the page receives sits under the key `oid`.

Tests: `P2 source: an agent has no path to GameEngine` (agent files name no runner-only member, `AgentContext` holds
only `int Seat`, `SplitMix64 Rng`, `PlayerSeat Me`, only the runner names `GameEngine`; ablation: the pattern catches
each runner-only name it lists) · `P2 source: the page's state files read only a PlayerSeat` · `P2 ui: /api/state is
byte-identical when seat 1's library order differs, through the mulligan and first turn; no other seat's hand id
reaches the page (ablation)` (two cards of seat 1's decklist swapped, below its opening hand; the ablation adds one of
seat 1's hand ids to the state on the runner's side and the test catches it).

## P3 — A game is reproducible from its inputs, on every operating system.
The same engine version, deck files, seeds, caps and agent versions give the same bytes, on Windows and Linux, at any
`--parallel`. No clock, no unseeded randomness, no `System.Random`, no hash-ordered iteration in anything that reaches
a decision or a record, no dependence on thread scheduling, culture-invariant formatting (`InvariantGlobalization`).
All randomness is `SplitMix64` (`src/MtgPlay/SplitMix64.cs`); an agent's stream for a game is
`SplitMix64.Derive(gameSeed, seat, purpose)`, so one seat's draws never shift another's. Probabilities are integers
(`NextInt(100) < p`), never floats. Game `i` of a run uses game seed `S + i`; the engine seed is `7000000 + S + i`.
Every file is checked out byte-for-byte (`.gitattributes`: `* -text`).

Tests: `P3 prng: SplitMix64 known vectors` · `P3 prng: NextInt bounds, Permutation and Subset shapes` ·
`P3 prng: derived streams differ per seat and per purpose, and repeat per inputs` · `P5 random-2: 100 games, …; P=1
equals P=4` · `P6 records: golden seeds 0-2 byte-for-byte`. CI: the `cross-os` job fails unless the Windows and
Linux `records.jsonl` of the same run are byte-identical, and likewise `human-scripted.jsonl` (the page's scripted
games, seeds 0-2, test `P3/P4 ui: a scripted clicker plays seeds 0-2 …`).

## P4 — Every game is replayed from its log and must match.
After every game the runner calls `GameEngine.VerifyReplay()`: the engine rebuilds the state from its log and compares
it with the current state. The result (`Equal`) is the record's `replayOk`; `FirstDifference` is printed for a
mismatch. A verify that throws counts as a mismatch. Any `replayOk: false` makes the run exit non-zero.

Tests: `P4 replay: a tampered log fails the replay check (ablation), the untampered one passes` (one combat damage
event changed by one: the rebuild from that log differs, and the record says `replayOk: false`) · `P5 random-2: 100
games, …` · `1.1.0 P4: a random-1 game that meets ManaSourcesRequest replays from its log`.

## P5 — An illegal answer is the agent's bug, recorded and never hidden.
The runner submits each answer once. If the engine rejects it, the runner never retries, repairs or hides it: the
seat's `rejections` counter goes up, the record's `agentError` keeps the seat and the first rejection reason, and the
game ends `endedBy: "agentError"`. The one exception is a follow-up the agent's own written decision rule defines
(random-1's menace rule on blocks: up to 5 added blockers, then no blocks), which is part of that one decision and
lives in the agent (`IAgent.FollowUp`), not the runner. Since play 0.1.12 (ruling PLAY-2026-12-12-repin-0.3.39 §6
item 4, engine 0.3.40) random-1 and random-2 have a second one: when the engine refuses a target, the agent tries the
request's other targets in random order (no-ward targets first), and when none is left it backs out with a
`CancelResponse` if the request is cancelable; otherwise there is no follow-up and P5 holds as written. The runner
counts these per seat (`targetRetries`, `cancels` in `summary.json`), never as rejections or in the record. A request kind an agent has no rule for ends the game
`agentError` with the kind's name; agents never guess. Any `agentError` makes the run exit non-zero.

**The human seat** (ruling PLAY-2026-12-05-human-seat-interface): a person's illegal click is not an agent bug. If the
engine rejects the human seat's answer, the page shows the engine's reason and the same request is asked again; the
seat's `rejections` counter goes up and the game goes on (no `agentError`). The page answers only with options the
pending request lists (option indices); an index the request does not list is refused by the server and never sent to
the engine. A request kind with no page form shows its name and a Concede button, never a text box. Bots keep P5 as
written above.

Tests: `P5 runner: an illegal answer ends the game agentError and is counted` · `P5 runner: an unknown request kind
ends the game agentError naming the kind` · `random-1: a request kind it has no rule for fails by name` ·
`random-1: menace follow-up edges` · `§6.4 refused target: random-1 and random-2 try the other targets in random order
(no-ward first), then cancel; not cancelable: no follow-up (P5); ward preferred on the first pick` · `§6.4 refused
target, runner: retries and cancels are counted per seat for the run summary, never as rejections or in the record` · `P5 ui: a rejected human answer shows the engine's reason, is counted, and the
request is asked again` · `P5 random-2: 100 games, every seat 0 rejections, every game replays, no mana
ability outside a plan; P=1 equals P=4` (the random-1 proof against play 0.1.1's records was retired at 0.1.6: the
engine's games changed, CR 103.8c and 601.2g).

## P6 — Records are data: byte-stable, versioned, and free of timings.
`records.jsonl` holds one `play-record/2` object per game, in game-seed order, keys in the fixed order of
`docs/RECORD.md`, UTF-8 without BOM, `\n` line ends, integers only. No wall-clock time, no machine name, no path.
Timings live only in `summary.json`, which is not a record. A schema change bumps `schema` and is a design change
(written walkthrough first). The golden files `tests/golden/records-seed0-2.jsonl` (random-1) and `records-random2-seed0-2.jsonl` are regenerated only with
`dotnet run --project src/MtgPlay.Tests -c Release -- --regen-golden`, with the reason stated in the commit message.

Tests: `P6 records: schema, key order, integers only, no timings` · `P6 records: golden seeds 0-2 byte-for-byte`.

## P7 — No packages and no network without a ruling.
No NuGet package (no `PackageReference` anywhere) and no network at build, test or run time, with the one exception
below for card pictures. `nuget.config` clears
every package source, so a restore that would need one fails. Only the .NET SDK and the vendored engine binary.
Adding a package needs a ruling.

Allowed by the user's ask for self-contained Windows builds (ROADMAP "Milestone 3 release", 2026-12-23): CI's
Windows publish step (`verify-windows.yml`) downloads Microsoft's own runtime and app-host packs from nuget.org, through a temporary config
file; the repo's `nuget.config` stays cleared and no code references a package.

Allowed by ruling PLAY-2026-12-05-human-seat-interface: `src/MtgPlay.Ui` uses the `Microsoft.NET.Sdk.Web` SDK and its
shared framework `Microsoft.AspNetCore.App`, both part of the .NET SDK (not packages), and listens on `127.0.0.1`
only (`IPAddress.Loopback`), never on other interfaces. Its page (`wwwroot/`, hand-written HTML, CSS and JavaScript,
served from the assembly) loads nothing from outside the machine.

Allowed by the user's approval in the screen spec, ruling PLAY-2027-01-01-card-art: the program downloads card
pictures, only after the user confirms it in a box that names the source, the number of files and the rough size, only
from `api.scryfall.com` and `cards.scryfall.io` (`src/MtgPlay.Ui/CardArt.cs`, no redirects followed), only for the
cards and tokens of the four decks, into the user's local app data. The page still loads only from `127.0.0.1`; no
picture goes into the repo, a build, a bug report or a record. Without pictures the game works as before, offline.

Tests: `P7 art: only CardArt.cs knows an outside address, and it is Scryfall's two hosts` ·
`art: nothing is asked before the confirmation, and without pictures the page is as before` ·
`art: a stopped download resumes, asking only for the decks' cards and tokens that are missing` ·
`art: a card Scryfall lacks stays plain, and a picture on another host is never asked` ·
`P1/P7 source: no reflection, no packages, no package sources` · `P7 ui: the server listens on 127.0.0.1 only` ·
`P7 ui: the page loads nothing from outside the machine (no http(s) address but 127.0.0.1 in wwwroot)`. CI builds with the cleared sources on both
operating systems.
