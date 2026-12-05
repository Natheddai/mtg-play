# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.4
- **Code head:** `fe430f5` (move to .NET 10, no ruling: the user's decision 2026-12-05 to leave .NET 8, which is end of
  life). Branch `claude/project-thread-r0laoh`, stacked on pull request 3 (`claude/project-thread-fb1mrn`, interface
  slice 1); merge 3 first. This file and `reports/2026-12-05-fe430f5.md` are the commit after it.
- **Current ruling:** `rulings/PLAY-2026-12-05-ui-slice1.md` (interface UI-1): done, awaiting review and the user's
  hands-on try. Decision record `rulings/PLAY-2026-12-05-human-seat-interface.md`. Bot v1 step 2
  (`PLAY-2026-12-05-bot-v1-step2.md`, on mtg-reviewer) still waits for the engine's combat preview relayed; it commits
  `PLAY-2026-12-05-bot-v1-review.md` first.
- **Way of working:** branch + pull request (`CLAUDE.md` from `rulings/play/CLAUDE.start.md`); the user merges.
- **Emulated branch protection (2026-12-05, infra PR 2):** `.claude/settings.json` denies pushes to `main`, force-pushes,
  branch deletes and `git reset --hard origin/main`; CI `main-guard` / `merged-via-pr` goes red on a push to `main` that is
  not a merged pull request. GitHub itself does not protect `main` (free plan).
- **Interface:** `src/MtgPlay.Ui` (`dotnet run --project src/MtgPlay.Ui -c Release`, `--port` default 5170,
  `--no-browser`): one game at a time, seat 0 human (`HumanAgent`, agentVersion = `PlayVersion.Current`), seats 1-3
  random-2, the other decks in the order dain, frodo, slow_samurai, vrondiss. Finished games append to
  `out/human-games.jsonl`. The runner's loop is `Runner.Session` (steppable); `Runner.PlayGame` is a Session with no
  external seat. Windows build: CI artifact `mtg-play-ui-windows` (framework-dependent, needs the ASP.NET Core Runtime
  10.0 x64, `START.txt` inside).
- **Engine pin:** 0.3.32, player surface `PlayerApi` 1.0.0 (`engine/0.3.32/`, from mtg-reviewer
  `relay/engine-player-0.3.32/`, engine code `22062bd`). `engine/0.3.32/PLAYER_API.md` is the reference for what may be
  called.
- **Decks pin:** compiler `cb453d1` (`decks/`, from mtg-reviewer `relay/compiler-decks-cb453d1/`): dain, frodo,
  slow_samurai, vrondiss. The compiler's 0.3.32 deck files come in a later re-pin.
- **Agents:** random-1 1.0.1, random-2 1.0.0 (bot v1's yardstick), human (the page; version = play version). bot-v1
  1.0.0 planned (`docs/BOT_V1.md`), not built.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2 (`docs/RECORD.md`; summary.json is play-summary/2). Golden:
  `tests/golden/records-seed0-2.jsonl` (random-1) and `records-random2-seed0-2.jsonl`, both at 15 turns per seat.
  random-1 proof fixture: `tests/golden/random1-0.1.1-seed0-99.jsonl` (0.1.1's records, 60 per seat, 16,000 steps).
  The page's scripted games (seeds 0-2, first listed option) write `out/human-scripted.jsonl`; CI compares it across
  operating systems (not a golden file).
- **Caps:** `--max-turns-per-seat` (default 60). Step cap default 10,000 and log cap 20,000 per 60 engine turns (40,000
  and 80,000 at four seats).
- **Last CI (before .NET 10):** runs 47491070643 (push) and 47491089609 (pull_request) on `9f0025e`: all 4 jobs success on each, Windows
  suite 35/35, `cross-os` identical for both files, artifact `mtg-play-ui-windows`. Before this slice:
  run 47468025605 on `7231f95`, all 4 jobs success; long run 47468030512 (1,000 games, identical on both OSes); mixed
  run 47468033503 (random-2 vs three random-1: 80.0%).
- **Toolchain:** .NET 10 SDK, all projects `net10.0` (10.0.115 locally via apt; CI `10.0.x`). The engine binary is
  net8.0 and loads on the .NET 10 runtime, no packages. CI artifact downloads are blocked from
  the build workspace.

## Open items
- **O-1** Baselines for the bot v1 ruling: random-1 vs itself wins 90% at 60 per player, 98% past 25 turns. Four
  random-2: every game won, median 28, p95 42, 68% past 25. One random-2 vs three random-1: random-2 wins 80%.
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
