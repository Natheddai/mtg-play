# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.11
- **Code head:** `f45ea14` (re-pin to engine 0.3.39, part A of `PLAY-2026-12-12-repin-0.3.39.md`, on `main` `ffebf17` =
  play 0.1.10). Branch `claude/project-thread-m5msp8`, mtg-play PR (link in the report). This file and the report are
  the commit after it. Before it: 0.1.10 (UI-2, PR 11).
- **Current ruling:** `rulings/PLAY-2026-12-12-repin-0.3.39.md` (part A done here). Also committed this slice:
  `PLAY-2026-12-12-6fce550-review.md`. Next: part B (§6, play 0.1.12 on engine 0.3.40: Back on cancelable prompts,
  "Sacrifice Treasure" sources, refusals shown, agents retry refused targets; removes this slice's Start anyway step),
  when `relay/engine-player-0.3.40/` is on mtg-reviewer `main` and this slice has merged. Then UI-3 (O-14) when ruled.
  Bot v1 step 2 (`PLAY-2026-12-05-bot-v1-step2.md`, on mtg-reviewer) can now use the combat preview (PlayerApi 1.2.0);
  it commits `PLAY-2026-12-05-bot-v1-review.md` first.
- **Way of working:** branch + pull request (`CLAUDE.md` from `rulings/play/CLAUDE.start.md`); the review thread
  merges after an approving verdict and green CI; the user decides direction and Magic rules. GitHub `protect-main`
  ruleset on `main` (pull request required, no force-push or delete).
- **Interface:** `src/MtgPlay.Ui` (`dotnet run --project src/MtgPlay.Ui -c Release`, `--port` default 5170,
  `--no-browser`): one game at a time, seat 0 human (`HumanAgent`, agentVersion = `PlayVersion.Current`), seats 1-3
  random-2, the other decks in the order dain, frodo, slow_samurai, vrondiss. Finished games append to
  `out/human-games.jsonl`. The runner's loop is `Runner.Session` (steppable); `Runner.PlayGame` is a Session with no
  external seat. From 0.1.10: a game log built by comparing the human seat's views after each engine step
  (`GameLog.cs`, `Session.AfterStep`; state JSON `log`), a combat panel, "Commander damage from you", clickable
  graveyard/exile with card text, §4b search wording ("Take none"), and Host/Origin/Content-Type checks on every
  request. From 0.1.11: the engine's sentences (menus, target prompts, searches; "(ability n)" only where two lines
  read the same), search and arrange options named by card, entry-choice and mana-combination prompts, tagged mana
  piles, hybrid costs, "Chosen:" and "back face up" tags, and a "Start anyway / Back" step before a dimmed action
  (until part B). Auto-pass (from 0.1.11, the user's playtest, outside the ruling) also skips an `ActivateAbility`
  whose sentence reads "<cost>: Add …" (Sol Ring, Arcane Signet, a Treasure); a dimmed action still stops the page
  while a sacrifice-for-mana ability is offered. With no sentence it counts as before. Windows build: CI artifact `mtg-play-ui-windows` (framework-dependent); the user gets a
  self-contained zip in the project's shared folder instead (`mtg-play-0.1.11/`, `START.txt` inside).
- **Engine pin:** 0.3.39, player surface `PlayerApi` 1.3.0 (`engine/0.3.39/`, from mtg-reviewer
  `relay/engine-player-0.3.39/`, a .NET 10 build). `engine/0.3.39/PLAYER_API.md` is the reference (its header lists
  every change since 1.1.1). 1.3.0's sentences and card ids are never serialized: a request read back from a log has
  them null, and the page falls back to its older labels.
- **Decks pin:** compiler `87975a7` (`decks/`, from mtg-reviewer `relay/compiler-decks-87975a7/`): dain, frodo (Frodo
  v2), slow_samurai, vrondiss. Stand-in copies: dain 47, frodo 44, slow_samurai 48, vrondiss 51.
- **Agents:** random-1 1.1.0, random-2 1.1.0 (from 0.1.11: they answer `EntryChoiceRequest` with one draw over the
  options, plus "none" when allowed, and a combinations `ManaChoiceRequest` with one draw over the combinations; both
  answer `ManaSourcesRequest` with the engine's `Suggested`), human (the page; version = play version; auto-pass when
  `nothingToDo`). bot-v1 1.0.0 planned (`docs/BOT_V1.md`), not built.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2 (`docs/RECORD.md`; summary.json is play-summary/2). Golden:
  `tests/golden/records-seed0-2.jsonl` (random-1) and `records-random2-seed0-2.jsonl`, both at 15 turns per seat.
  The random-1 proof fixture (play 0.1.1's records) was retired at 0.1.6: the engine's games changed (CR 103.8c first
  draw, 601.2g targets), so "equal except engine and logDigest" no longer holds or means anything.
  The page's scripted games (seeds 0-2, first listed option) write `out/human-scripted.jsonl`; CI compares it across
  operating systems (not a golden file).
- **Caps:** `--max-turns-per-seat` (default 60). Step cap default 10,000 and log cap 20,000 per 60 engine turns (40,000
  and 80,000 at four seats).
- **Workflows:** all three `permissions: contents: read`, actions pinned to commit SHAs (listed in the 0.1.10 report;
  bumps come with a ruling, no automatic updater), manual-run inputs via `env`, checked before use (agent names against
  `MtgPlay.Cli agents`).
- **Last CI:** in `reports/2026-12-12-f45ea14.md` (code head `f45ea14`, Windows and Linux, every job).
- **Toolchain:** .NET 10 SDK, all projects `net10.0` (10.0.116 locally via apt; CI `10.0.x`). The engine binary is
  net10.0 (from 0.3.34), no packages. CI artifact downloads are blocked from
  the build workspace.

## Open items
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
- **O-15** (playtest 2026-12-10) No way back out of a started cast or activation: the engine has no cancel in 0.3.39.
  0.1.11 asks "Start anyway / Back" before a dimmed action only. Part B (engine 0.3.40, `Cancelable`) closes it.
- **O-21** (0.1.11) A search that finds nothing gets no log line ("The search found no matching card.", ruling §2.11):
  `GameLog` compares views after each engine step and can't tell a search's shuffle from any other shuffle. Needs a
  search event on the surface (O-12a) or a cheaper signal.
- **O-1** Baselines for the bot v1 ruling (0.1.11, engine 0.3.39, agents 1.1.0, decks 87975a7, 100 games per run, seed
  0; 0.1.9 in brackets): random-1 ×4 wins 96% at 60 per player [96%] (median 35 [35], p95 51 [54]), 89% past 25 turns
  [89%]. random-2 ×4: 99% won [99%], median 19 [20], p95 39 [39], 20% past 25 [21%]. random-2 vs three random-1,
  random-2 rotated through every seat: seat 0 88% [88%], seat 1 87% [87%], seat 2 90% [90%], seat 3 85% [86%];
  **all seats 87.5% [87.8%]**. Compare bot v1 with the all-seat number only.
- **O-20** (UI-2) The log can't show who caused a change, the order inside one engine step, hidden reasons, prevented
  damage, tapping, or an exiled card's owner (engine: exile `CardView` has no owner). Waits on O-12a and that owner
  field. Log kinds not reached by the pinned decks: exiled from the battlefield, battlefield to command zone, exile
  added/left, put into a hand other than by drawing, poison, left the game.
- **O-19** No screenshot of the page can be taken in the build workspace (no headless browser; the Playwright
  download is blocked; don't install tools to work round it). UI-2 used the ruling's fallback: a page test per
  screenshot, and the user's Windows try as the visual check.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-6** The menace retry keys on the engine's message text; the engine has no structured rejection reason.
- **O-8** Engine ask: no mana-ability flag on `AvailableAction` (0.1.11's auto-pass reads the 1.3.0 sentence instead). random-2 takes an `ActivateAbility` only when it needs
  a plan, so it skips free non-mana activations (fetch lands, Commander's Sphere's sacrifice). With the flag: random-2
  1.1.0.
- **O-9** Engine ask: no target count on the surface. The ward guard leaves out every cast while ward is out (wider than
  "targeted casts"); ChooseCopyTargets counts the copied spell's targets on the stack. Ruled (slice 3 review): random-1
  stays 1.0.1 until a deck with ward or a target count arrives.
- **O-10** Bot v1 build had waited on engine ask 3 (combat preview, now in PlayerApi 1.2.0) plus 3b (legal blockers per attacker; previews of other
  seats' attacks). New asks from the walkthrough: 4 confirmed (no "enters tapped" fact), 5 (no description of what an
  activated ability does; bushido absent from `Keywords`). See `docs/BOT_V1.md` §8.
- **O-12** Interface engine asks (from UI-1): (a) what the other players did between your decisions (seat-filtered
  events, `PLAYER_API.md` §3); (c) a target count on target requests (O-9; the page lets you pick 1..all and the
  engine judges); (e) per-id sentences for trigger and replacement ordering (A-4). (b) card ids in searches and (d)
  ability sentences arrived in PlayerApi 1.3.0 and are used from 0.1.11.
- **O-13** UI-1 has no "start over" while a game runs (restart the program, or concede first). Kinds never met in 100
  random-2 games but given a form anyway: AbilityCostChoice, ChooseCopyTargets, ReplacementOrder, EntryChoiceRequest.
  §2 forms the pinned decks never reach (tested on constructed requests): entry choices, mana combinations, ByRule or
  HybridAs allocations, hybrid costs, tagged piles, chosen type or colour, back face up.
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.
