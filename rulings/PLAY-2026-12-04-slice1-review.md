# Play ruling — slice 1 review: approved, with three small fixes for the next slice

Date: 2026-12-04 · **Builder model: Sonnet** (small runner and adapter changes; no new design). Fresh chat. **This is slice 2, to do now** (play 0.1.1): commit this file verbatim as its first commit, make the fixes below, push, report, stop. It does not wait for engine 0.3.32; the re-pin is the slice after. Roadmap: **milestone 2**, closing its first slice and **R-1** (games/sec).

**In plain terms:** slice 1 does what was ruled. 1,000 games on Windows and Linux give byte-identical records, every game replays from its log, and no illegal move was made. The random player is far too weak to ever win, which is the table as ruled; the user has decided to add a second random player later (random-2, with the bot v1 ruling). This slice makes the small fixes and the user's new game-length rules (a cap of 60 turns per player, and a report of how long games run). It costs one Sonnet session. Nothing is needed from the user except relaying this file.

## Evidence checked
- Heads: code `a0f7d63`, docs `0b0f036`. CI `ci` run 47420081373 on `0b0f036`: `docs-lint`, `build-test-run` (ubuntu, windows), `cross-os` all success. `long-run` run 47417780294 on `a0f7d63`: both OSes and `cross-os` success. Run IDs, heads and numbers match the report.
- Read: `EngineAccess.cs`, `RandomAgent.cs`, the runner's cap and life code, `docs/RECORD.md`.

## The report's "Interpretations and additions"
1. **Extra reads in `EngineAccess.cs`: approved, with one fix.** Ward-on-battlefield, `NeedsTargets`, `TargetsRequired` and menace are public table information, and keeping them in the adapter is P2 as ruled. **Fix:** `HasKeyword` must not read `CardDefinition.GrantedKeywords`. In the engine that field is *the keywords a grant-keyword spell gives to others until end of turn* (`Cards.cs` G1, e.g. Concerted Care), not keywords the card has. Read `Keywords` only. No effect today, because no deck card grants or has menace or ward. Effective keywords after continuous effects come with `PlayerView.Keywords` and `WardCost` (engine `docs/PLAYER_API.md`); switch to those in the re-pin.
2. **Menace retry belongs to the agent, and retries are not counted: approved.** It matches "all of that is one agent decision". The trigger is the engine's message text (`"has menace and must be blocked"`, Engine.cs). That is acceptable while the engine has no structured rejection reason; note it in `HANDOFF.md`.
3. **`caps` and `agentError` record keys: approved.** They record inputs and outcome, not timings. The keys stay under `play-record/1` because nothing outside this repo reads records yet. From the next change on, any key change means a new schema version.
4. **`finalLife` from the state rebuilt from the log: approved.** P4 already proves that state equals the engine's final state, so this is the engine's own number with no rules logic in Play. **Fix (cost):** the runner rebuilds twice per game (`ReplayMatches` and `LifeFromLog`). Rebuild once and use it for both.
5. **`turns: 61` on capped games: approved as documented** (`RECORD.md`: the highest turn number started). The engine counts every player's turn, though, so the 60-turn cap was only **15 turns per seat** in a four-player game. **The user has ruled the cap is 60 turns per player:** see the fixes below.
6. **SearchLibrary and copy-target clamps: approved.** Finding fewer than asked is legal in a hidden-zone search. A copy can take no more targets than are offered.
7. CRLF normalisation for `logDigest` and agent version `1.0.0`: approved. The engine has been asked to write `\n` always; when the pinned engine does, keep the normalisation (it costs nothing and guards older logs).

## This slice (play 0.1.1)
- `HasKeyword` without `GrantedKeywords` (keywords and ward from `PlayerView` come with the 0.3.32 re-pin). This changes random-1's behaviour only in cases the four decks never reach, but by the Start doc's rule bump it to **`1.0.1`**.
- One log rebuild per game.
- `HANDOFF.md`: the menace retry keys on the engine's message text.
- **Turn cap per player (user, 2026-12-04):** `--max-turns-per-seat N` (default 60) replaces `--max-turns`. The game stops once the engine's turn number passes N × seats (240 for four players). Scale the step and log caps by the same factor and report how often each fired. `caps` in the record states the per-seat turns and the engine-turn limit. That changes the record's shape, so it becomes **`play-record/2`** (update `docs/RECORD.md`). Regenerate the golden files, giving this reason in the commit message.
- **Game length in the summary (user, 2026-12-04):** `summary.json` gains, in turns per player (the engine's turn number divided by the seats, rounded up), the median and the 95th percentile game length, and the count of games past **25 turns per player** (the slow-game line; bot v1's check is that fewer than 5% pass it). Records are unchanged (they already carry `turns`). The CI determinism runs may keep a short cap of their own (pass `--max-turns-per-seat`), since they only compare bytes.
- The user has decided on a second random player, random-2, as bot v1's yardstick; it gets its own ruling once engine 0.3.32 is pinned. Don't start it here.

## Report
The usual template with the CI link line (both systems and `cross-os`), the 100-game CI run's `endedBy` counts, the new game-length lines from the summary, and a 1,000-game `long-run` at the new cap with games per second and how often each cap fired.

## Findings sent on
- Finding 1 (random-1 never wins) → the user, with options; it decides the bot v1 ruling.
- Finding 2 (`LogToJson` line endings) → the engine's step-2 go-ahead.
- Finding 3 (no ward or menace in the decks) → noted; unit tests are the coverage for now.
