# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.1
- **Code head:** `5f815ff` (slice 2). This file and `reports/2026-12-04-5f815ff.md` are the docs-only commit after it.
- **Current ruling:** `rulings/PLAY-2026-12-04-slice1-review.md` — done, awaiting review.
- **Engine pin:** 0.3.31 (`engine/0.3.31/`, from mtg-reviewer `relay/engine-checkcard-0.3.31/`, engine code `b5ef9a4`).
  Re-pin to 0.3.32 is the next slice.
- **Decks pin:** compiler `cb453d1` (`decks/`, from mtg-reviewer `relay/compiler-decks-cb453d1/`): dain, frodo,
  slow_samurai, vrondiss.
- **Agents:** random-1 1.0.1.
- **Record schema:** play-record/2 (`docs/RECORD.md`; summary.json is play-summary/2). Golden: `tests/golden/records-seed0-2.jsonl`
  (made at 15 turns per seat, the length the suite runs).
- **Turn cap:** `--max-turns-per-seat` (default 60; engine-turn limit = that x seats). Step and event caps default to
  4000 and 20000 x limit / 60.
- **Last CI:** run 47453661370 on `5f815ff`, all 4 jobs success (Windows + Linux). 1,000-game long-run 47453671710 on
  `5f815ff`: success, records identical on both OSes.
- **Toolchain:** .NET 8 SDK (8.0.134 locally; CI `8.0.x`), no packages.

## Open items
- **O-1** random-1 wins 90% of games at the 60-per-player cap (it won none at 15). The yardstick and the slow-game
  check (98% past 25 turns per player) are for the bot v1 ruling.
- **O-2** Engine finding to relay: `LogToJson` line endings depend on the OS (slice-1 report Finding 2). mtg-play normalises.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-5** When the engine's player surface (`PlayerView`) ships, `EngineAccess.cs` is what changes (P2); keywords and
  ward then come from `PlayerView.Keywords` and `WardCost`.
- **O-6** random-1's menace retry keys on the engine's message text (`"has menace and must be blocked"`); the engine has
  no structured rejection reason. Retries are not counted as rejections.
- **O-7** The step cap (16,000 at four seats) ends 9.6% of games, the turn cap 0.2% (slice-2 report Finding 1). Waiting
  for a ruling on the default step cap.
