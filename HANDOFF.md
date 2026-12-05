# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.2
- **Code head:** `7231f95` (slice 3). This file and `reports/2026-12-05-7231f95.md` are the docs-only commit after it.
- **Current ruling:** `rulings/PLAY-2026-12-05-slice3.md`: done, awaiting review.
- **Engine pin:** 0.3.32, player surface `PlayerApi` 1.0.0 (`engine/0.3.32/`, from mtg-reviewer
  `relay/engine-player-0.3.32/`, engine code `22062bd`). `engine/0.3.32/PLAYER_API.md` is the reference for what may be
  called.
- **Decks pin:** compiler `cb453d1` (`decks/`, from mtg-reviewer `relay/compiler-decks-cb453d1/`): dain, frodo,
  slow_samurai, vrondiss. The compiler's 0.3.32 deck files come in a later re-pin.
- **Agents:** random-1 1.0.1, random-2 1.0.0 (bot v1's yardstick).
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
  "targeted casts"); ChooseCopyTargets counts the copied spell's targets on the stack. Waiting on a ruling about whether
  the wider guard needs a random-1 version bump.
