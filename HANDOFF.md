# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.8
- **Code head:** `2abd945` (re-pin to engine 0.3.35 + decks `2c236a8`: Embercleave, Mithril Coat, Maul of the Skyclaves,
  Forebear's Blade, Withstand Death in; on top of 0.1.7, merged from `main` `f201109`). Branch
  `claude/project-thread-64xqye`. This file and `reports/2026-12-10-2abd945.md` are the commit after it. Before it:
  0.1.7 (show the build, mtg-play PR 8, merged `f201109`).
- **Current ruling:** `rulings/PLAY-2026-12-10-deck-refresh-0.3.35.md` with `-amend.md` (version 0.1.8, base on 0.1.7,
  copy the screen to the user's PC). Also committed: `PLAY-2026-12-10-repin-review.md`, `PLAY-2026-12-10-build-version-review.md`.
  Bot v1 step 2 (`PLAY-2026-12-05-bot-v1-step2.md`, on mtg-reviewer) still waits for the engine's combat preview
  (`PlayerApi` 1.2.0); it commits `PLAY-2026-12-05-bot-v1-review.md` first.
- **Way of working:** branch + pull request (`CLAUDE.md` from `rulings/play/CLAUDE.start.md`); the review thread
  merges after an approving verdict and green CI; the user decides direction and Magic rules. GitHub `protect-main`
  ruleset on `main` (pull request required, no force-push or delete).
- **Interface:** `src/MtgPlay.Ui` (`dotnet run --project src/MtgPlay.Ui -c Release`, `--port` default 5170,
  `--no-browser`): one game at a time, seat 0 human (`HumanAgent`, agentVersion = `PlayVersion.Current`), seats 1-3
  random-2, the other decks in the order dain, frodo, slow_samurai, vrondiss. Finished games append to
  `out/human-games.jsonl`. The runner's loop is `Runner.Session` (steppable); `Runner.PlayGame` is a Session with no
  external seat. Windows build: CI artifact `mtg-play-ui-windows` (framework-dependent, needs the ASP.NET Core Runtime
  10.0 x64, `START.txt` inside).
- **Engine pin:** 0.3.35, player surface `PlayerApi` 1.1.0 (`engine/0.3.35/`, from mtg-reviewer
  `relay/engine-player-0.3.35/`, a .NET 10 build; `PLAYER_API.md` byte-identical to 0.3.34's). `engine/0.3.35/PLAYER_API.md` is the reference; its §4a governs
  `ManaSourcesRequest` (its §4 sentence "target options already exclude unpayable ones" is stale, engine finding F1).
- **Decks pin:** compiler `2c236a8` (`decks/`, from mtg-reviewer `relay/compiler-decks-2c236a8/`): dain, frodo (Frodo
  v2), slow_samurai, vrondiss. Stand-in copies: dain 61, frodo 59, slow_samurai 57, vrondiss 58.
- **Agents:** random-1 1.0.3, random-2 1.0.2 (0.1.8: version bump only, engine and decks changed; both answer `ManaSourcesRequest` with the engine's `Suggested`; no other
  change), human (the page; version = play version; auto-pass when `nothingToDo`; from 0.1.6 a "Tap mana" prompt with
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
- **Last CI:** in `reports/2026-12-10-41baae0.md` (this pull request's head, Windows and Linux).
- **Toolchain:** .NET 10 SDK, all projects `net10.0` (10.0.115 locally via apt; CI `10.0.x`). The engine binary is
  net10.0 (from 0.3.34), no packages. CI artifact downloads are blocked from
  the build workspace.

## Open items
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
- **O-15** (playtest 2026-12-10) No way back out of a started cast or activation (misclick): the engine has no cancel.
  A page-only "Cast X? Yes / Back" step is possible; a real cancel is an engine ask.
- **O-1** Baselines for the bot v1 ruling (0.1.8, engine 0.3.35, decks 2c236a8, 100 games per run, seed 0; 0.1.6 re-run
  the same way in brackets): random-1 ×4 wins 95% at 60 per player [88%] (median 41 [45], p95 58 [61]), 98% past 25
  turns [99%]. random-2 ×4: every game won [same], median 23 [28], p95 35 [39], 37% past 25 [69%]. random-2 vs three
  random-1, random-2 rotated through every seat: seat 0 98% [93%], seat 1 87% [80%], seat 2 92% [97%], seat 3 67% [57%];
  **all seats 86.0% [81.8%]**. Compare bot v1 with the all-seat number only.
- **O-18** The user's PC copy of the page (`C:\Users\Nathe\Downloads\ai access\Click here\Browser screen`) is not the
  project's shared folder: a build must be copied to the PC itself (folder access), with the game closed (Windows locks
  the program files while it runs), and checked by reading the files back.
- **O-17** Engine finding F3: an untargeted activated ability with a short pool still has to float mana first (the
  page's "tap mana for me" covers it); `ManaSourcesRequest` only follows an activation that started.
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
  `ArrangeLibraryTopRequest` / `AssignFoundCardsRequest` (the page can show only "Card #id"); (c) a target count on
  target requests (O-9; the page lets you pick 1..all and the engine judges); (d) a sentence per activated ability on
  `AvailableAction` (ask 5); (e) per-id sentences for trigger and replacement ordering (A-4).
- **O-13** UI-1 has no "start over" while a game runs (restart the program, or concede first). Kinds never met in 100
  random-2 games but given a form anyway: AbilityCostChoice, ChooseCopyTargets, ReplacementOrder.
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.
