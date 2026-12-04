# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.0
- **Code head:** `a0f7d63` (slice 1). This file and `reports/2026-12-04-a0f7d63.md` are the docs-only commit after it.
- **Current ruling:** `rulings/PLAY-2026-12-04-slice1.md` — done, awaiting review.
- **Engine pin:** 0.3.31 (`engine/0.3.31/`, from mtg-reviewer `relay/engine-checkcard-0.3.31/`, engine code `b5ef9a4`).
- **Decks pin:** compiler `cb453d1` (`decks/`, from mtg-reviewer `relay/compiler-decks-cb453d1/`): dain, frodo,
  slow_samurai, vrondiss.
- **Agents:** random-1 1.0.0.
- **Record schema:** play-record/1 (`docs/RECORD.md`). Golden: `tests/golden/records-seed0-2.jsonl`.
- **Last CI:** run 47417173209 on `a0f7d63`, all 4 jobs success (Windows + Linux). 1,000-game long-run 47417780294 on
  `a0f7d63`: success, records identical on both OSes.
- **Toolchain:** .NET 8 SDK (8.0.134 locally; CI `8.0.x`), no packages.

## Open items
- **O-1** random-1 never wins: every game so far is turn-capped (report Finding 1). Yardstick change needs a ruling.
- **O-2** Engine finding to relay: `LogToJson` line endings depend on the OS (report Finding 2). mtg-play normalises.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-4** Reviewer to confirm the slice-1 interpretations (report "Interpretations and additions": extra
  `EngineAccess` reads, `caps` and `agentError` record keys, `finalLife` from the rebuilt state, turn-cap counting).
- **O-5** When the engine's player surface (`PlayerView`) ships, `EngineAccess.cs` is what changes (P2).
