# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.2
- **Code head:** `7231f95` (slice 3, unchanged). Bot v1 step 1 is docs only: walkthrough `docs/BOT_V1.md` (`9a9065c`),
  this file and `reports/2026-12-05-9a9065c.md` after it, on branch `claude/project-thread-fkw13l` (pull request, not `main`).
- **Current ruling:** `rulings/PLAY-2026-12-05-bot-v1.md` step 1 (walkthrough): done, awaiting review. Step 2 (the build)
  waits for the review and for the engine's combat preview (player surface 1.1) relayed and re-pinned.
- **Way of working:** branch + pull request (`CLAUDE.md` from `rulings/play/CLAUDE.start.md`); the user merges.
- **Emulated branch protection (2026-12-05, infra PR):** `.claude/settings.json` denies pushes to `main`, force-pushes,
  branch deletes and `git reset --hard origin/main`; CI `main-guard` / `merged-via-pr` goes red on a push to `main` that is
  not a merged pull request. GitHub itself does not protect `main` (free plan).
- **Engine pin:** 0.3.32, player surface `PlayerApi` 1.0.0 (`engine/0.3.32/`, from mtg-reviewer
  `relay/engine-player-0.3.32/`, engine code `22062bd`). `engine/0.3.32/PLAYER_API.md` is the reference for what may be
  called.
- **Decks pin:** compiler `cb453d1` (`decks/`, from mtg-reviewer `relay/compiler-decks-cb453d1/`): dain, frodo,
  slow_samurai, vrondiss. The compiler's 0.3.32 deck files come in a later re-pin.
- **Agents:** random-1 1.0.1, random-2 1.0.0 (bot v1's yardstick). bot-v1 1.0.0 planned (`docs/BOT_V1.md`), not built.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2 (`docs/RECORD.md`; summary.json is play-summary/2). Golden:
  `tests/golden/records-seed0-2.jsonl` (random-1) and `records-random2-seed0-2.jsonl`, both at 15 turns per seat.
  random-1 proof fixture: `tests/golden/random1-0.1.1-seed0-99.jsonl` (0.1.1's records, 60 per seat, 16,000 steps).
- **Caps:** `--max-turns-per-seat` (default 60). Step cap default 10,000 and log cap 20,000 per 60 engine turns (40,000
  and 80,000 at four seats).
- **Last CI:** run 47468025605 on `7231f95`, all 4 jobs success (Windows + Linux). Long run 47468030512 on `7231f95`
  (1,000 games, four random-2): success, records identical on both OSes. Mixed run 47468033503 (random-2 vs three
  random-1, rotated, Linux): random-2 won 80.0%.
- **Toolchain:** .NET 8 SDK (8.0.134 locally via apt; CI `8.0.x`), no packages. CI artifact downloads are blocked from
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
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.
