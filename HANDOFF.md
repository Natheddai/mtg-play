# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.10
- **Code head:** `8360cf6` (interface step UI-2 + the Dec 12 security part, on `main` `358cb6f` = play 0.1.9). Branch
  `claude/project-thread-qzoa2e`, mtg-play PR 11. This file and `reports/2026-12-12-8360cf6.md` are the commit after
  it. Before it: 0.1.9 (re-pin 0.3.37, PR 10).
- **Current ruling:** `rulings/PLAY-2026-12-12-ui-slice2.md` (as amended 2026-12-12). Also committed this slice:
  `PLAY-2026-12-05-ui-slice1-review.md`, `PLAY-2026-12-12-84ff4fc-review.md`. Next: UI-3 (saving a game and stepping
  through it, O-14) when ruled. Bot v1 step 2 (`PLAY-2026-12-05-bot-v1-step2.md`, on mtg-reviewer) still waits for the engine's combat preview
  (`PlayerApi` 1.2.0); it commits `PLAY-2026-12-05-bot-v1-review.md` first.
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
  request. Windows build: CI artifact `mtg-play-ui-windows` (framework-dependent, needs the ASP.NET Core Runtime
  10.0 x64, `START.txt` inside).
- **Engine pin:** 0.3.37, player surface `PlayerApi` 1.1.1 (`engine/0.3.37/`, from mtg-reviewer
  `relay/engine-player-0.3.37/`, a .NET 10 build). `engine/0.3.37/PLAYER_API.md` is the reference; its §4a governs
  `ManaSourcesRequest`, which from 1.1.1 also follows an untargeted activation sent with a short pool (F3 fixed). From
  1.1.1 a triggered ability's `AbilityTargetsRequest` may offer players and any controller's permanents.
- **Decks pin:** compiler `87975a7` (`decks/`, from mtg-reviewer `relay/compiler-decks-87975a7/`): dain, frodo (Frodo
  v2), slow_samurai, vrondiss. Stand-in copies: dain 47, frodo 44, slow_samurai 48, vrondiss 51.
- **Agents:** random-1 1.0.4, random-2 1.0.3 (unchanged in 0.1.10; both answer `ManaSourcesRequest` with the engine's
  `Suggested`), human (the page; version = play version; auto-pass when `nothingToDo`; from 0.1.6 a "Tap mana" prompt with
  "Tap for me" or clicked sources). bot-v1 1.0.0 planned (`docs/BOT_V1.md`), not built.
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
- **Last CI:** in `reports/2026-12-12-8360cf6.md` (code head `8360cf6`, Windows and Linux, every job).
- **Toolchain:** .NET 10 SDK, all projects `net10.0` (10.0.116 locally via apt; CI `10.0.x`). The engine binary is
  net10.0 (from 0.3.34), no packages. CI artifact downloads are blocked from
  the build workspace.

## Open items
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
- **O-15** (playtest 2026-12-10) No way back out of a started cast or activation (misclick): the engine has no cancel.
  A page-only "Cast X? Yes / Back" step is possible; a real cancel is an engine ask.
- **O-1** Baselines for the bot v1 ruling (0.1.9, engine 0.3.37, decks 87975a7, 100 games per run, seed 0; 0.1.8 in
  brackets): random-1 ×4 wins 96% at 60 per player [95%] (median 35 [41], p95 54 [58]), 89% past 25 turns [98%].
  random-2 ×4: 99% won [100%], median 20 [23], p95 39 [35], 21% past 25 [37%]. random-2 vs three random-1, random-2
  rotated through every seat: seat 0 88% [98%], seat 1 87% [87%], seat 2 90% [92%], seat 3 86% [67%];
  **all seats 87.8% [86.0%]**. Compare bot v1 with the all-seat number only.
- **O-20** (UI-2) The log can't show who caused a change, the order inside one engine step, hidden reasons, prevented
  damage, tapping, or an exiled card's owner (engine: exile `CardView` has no owner). Waits on O-12a and that owner
  field. Log kinds not reached by the pinned decks: exiled from the battlefield, battlefield to command zone, exile
  added/left, put into a hand other than by drawing, poison, left the game.
- **O-18** The user's PC copy of the page (`C:\Users\Nathe\Downloads\ai access\Click here\Browser screen`) is not the
  project's shared folder: a build must be copied to the PC itself (folder access), with the game closed (Windows locks
  the program files while it runs), and checked by reading the files back. 0.1.9: no tool reached the PC, so not
  copied; the shared folder `click-here/Browser screen/` was missing in this project and was recreated with the 0.1.9
  build (new `START.bat`, `READ ME.txt`). 0.1.10 replaced it there; the PC copy is still not done.
- **O-19** No screenshot of the page can be taken in the build workspace (no headless browser; the Playwright
  download is blocked; don't install tools to work round it). UI-2 used the ruling's fallback: a page test per
  screenshot, and the user's Windows try as the visual check.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-6** The menace retry keys on the engine's message text; the engine has no structured rejection reason.
- **O-8** Engine ask: no mana-ability flag on `AvailableAction`. random-2 takes an `ActivateAbility` only when it needs
  a plan, so it skips free non-mana activations (fetch lands, Commander's Sphere's sacrifice). With the flag: random-2
  1.1.0.
- **O-9** Engine ask: no target count on the surface. The ward guard leaves out every cast while ward is out (wider than
  "targeted casts"); ChooseCopyTargets counts the copied spell's targets on the stack. Ruled (slice 3 review): random-1
  stays 1.0.1 until a deck with ward or a target count arrives.
- **O-10** Bot v1 build waits on engine ask 3 (combat preview) plus 3b (legal blockers per attacker; previews of other
  seats' attacks). New asks from the walkthrough: 4 confirmed (no "enters tapped" fact), 5 (no description of what an
  activated ability does; bushido absent from `Keywords`). See `docs/BOT_V1.md` §8.
- **O-12** Interface engine asks (from UI-1): (a) what the other players did between your decisions (seat-filtered
  events, `PLAYER_API.md` §3); (b) the definition id of library cards in `SearchLibraryRequest` /
  `ArrangeLibraryTopRequest` / `AssignFoundCardsRequest` (the page shows "Matching card n" in a search, "Card #id" elsewhere); (c) a target count on
  target requests (O-9; the page lets you pick 1..all and the engine judges); (d) a sentence per activated ability on
  `AvailableAction` (ask 5); (e) per-id sentences for trigger and replacement ordering (A-4).
- **O-13** UI-1 has no "start over" while a game runs (restart the program, or concede first). Kinds never met in 100
  random-2 games but given a form anyway: AbilityCostChoice, ChooseCopyTargets, ReplacementOrder.
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.
