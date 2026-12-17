# Play ruling — bot v1, step 2b: combat with the engine's preview, and the finish-line run

Date: 2026-12-17 · **Builder model: Sonnet. Reviewer: Sonnet** (START §10.1). Roadmap: **milestone 2**; this slice is meant to pass its finish line. After it, work stops for the user.

**In plain terms:** step 2a built bot v1 without combat. The engine now has the combat preview (0.3.41). This slice plugs the preview into bot v1's attacks and blocks, then plays 1,000 games against three random players to see whether bot v1 wins at least 70%.

## 0. Branch and first commits
Fresh branch from `origin/main`. Commits, in order: this ruling verbatim to `rulings/`; `rulings/play/PLAY-2026-12-17-credit-rules.md` and `rulings/play/CLAUDE.start.md` (as `CLAUDE.md`) again from mtg-reviewer main, verbatim (they add the Skills line; review `PLAY-2026-12-17-c19d6d8-review.md` follow-up 1). `PLAY-2026-12-05-bot-v1-step2.md` is already in `rulings/`: its §1 re-pin, §2 combat parts, §3 run and §4–§5 are this slice, except where this ruling differs (this ruling wins; its "Builder model: Opus" is replaced by START §10.1).

## 1. Re-pin (one commit)
- Engine: `relay/engine-player-0.3.41/` into `engine/0.3.41/`, byte-for-byte with `SHA256SUMS` and `SOURCE.txt`; remove `engine/0.3.40/`; sums test follows. Read `PLAYER_API.md` 1.5.0 and the engine's "For Play" notes (engine report `reports/2026-12-17-149fd45.md` is not yours to read; what you need is in `PLAYER_API.md`): read `Complete` and `Flags` before trusting a preview; every default the engine took is in `Choices`.
- Decks: `relay/compiler-decks-cfe9a2f/` into `decks/` the same way. Report each deck's land count and supported count after the re-pin.
- Goldens and baselines move with the re-pin; say which fields moved and why.

## 2. Build
- `bot-v1` **1.0.0**: replace `CombatStandIn` with `docs/BOT_V1.md` §5 through `PreviewCombat`/`PreviewBlocks`, `maxPreviewsPerDecision` 128 as the profile says. Bot v1 counts no damage, life or commander damage itself. A preview that is not `Complete`, or carries `Unexpected` or `Budget`, counts as unknown: take the safer side (don't attack with that creature; for blocks, block as if the bot would lose).
- Use `AvailableAction.IsManaAbility` for auto-pass where it replaces the sentence check (O-8), and `TargetsRequired` where it helps the ward guard; say which you changed.
- The equip guard (one equip per Equipment per turn) stays: engine 0.3.41 does not fix O-23.
- Tests: `docs/BOT_V1.md` §9 tests 10–15 now real (no PENDING), each with an in-game check that replays from the log (P4); test 21 still holds (same seeds, byte-identical records).

## 3. The finish-line run (CI, Linux)
- As step 2 §3: bot v1 against three random-2, 1,000 games, bot v1 rotated through the four deck seats (250 each), cap 60 turns per player; win rate with a 95% Wilson range, overall and per deck; capped games count as non-wins. **Bar: ≥ 70%.** Also report preview calls per game (mean, max) beside games per second.
- **Speed (engine F1):** a preview costs about 8 ms on the asker's own turn and about 75 ms when it runs to the next turn. If one job would pass 5 hours, split the run into a matrix of seed-range shards plus a final job that joins the shards' records and computes the numbers. The joined result must equal one unsplit run (the records are deterministic per seed); show it with a 20-game check in the suite. Never lower `maxPreviewsPerDecision` or change the bot to save time.
- The cross-OS 100-game check stays as it is.

## 4. Report and stop
Report as step 2 §5, plus: O-24 (Frodo's tall style now that the commander attacks), the speed numbers, and any preview flag counts (`Unexpected`, `Budget`, `HiddenZoneTouched`). Open the PR, then stop: this slice ends milestone 2, and work waits for the user.
