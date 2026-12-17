# Play ruling — bot v1, step 2: the build and the finish-line run

Date: 2026-12-05 · **Builder model: Opus** (an agent's decision rules, determinism and the record). Fresh thread. Roadmap: **milestone 2** (bot v1 + headless runner): this slice is meant to pass the milestone's finish line.

**In plain terms:** this builds the computer player whose plan was approved (`docs/BOT_V1.md`), then plays 1,000 games of it against three random players and measures whether it wins at least 70%. It also writes three short game summaries for the user to read and say whether they look like Magic. **It can't start yet:** it needs the engine's combat preview, which the engine builds next after multiple card types. The coordinator starts this slice only when `REVIEWER_STATUS.md` says the preview is relayed. It costs one Opus session. **What could go wrong:** the bot could miss 70% (then the report says by how much and why, and the reviewer and user decide), or games with previews could be slow. **Needed from the user:** reading the three game summaries.

## 0. Before starting
1. **Depends on:** this ruling and `PLAY-2026-12-05-bot-v1-review.md` on `Natheddai/mtg-reviewer` `main`; mtg-play PR 1 merged; and a relay folder `relay/engine-player-<version>/` whose `PLAYER_API.md` is `PlayerApi` 1.1.0 or later with the combat preview (`notes/engine-asks-player-surface-1.1.md` ask 3, with 3b). If any is missing, stop and say so.
2. Branch from `origin/main` (the branch your session is given). Commits, in order: `rulings/play/PLAY-2026-12-05-bot-v1-review.md` verbatim to `rulings/`; this ruling verbatim to `rulings/`; then the re-pin; then the build; then `HANDOFF.md` and the report.
3. Push, open a pull request against `main`, wait for CI on its head (every job, both systems). Then stop.

## 1. Re-pin (one commit)
- Engine: the newest `relay/engine-player-<version>/` (the one that carries the preview), byte-for-byte into `engine/<version>/` with its `SHA256SUMS` and `SOURCE.txt`; remove `engine/0.3.32/`. Tests that check the sums follow.
- Decks: the newest `relay/compiler-decks-<sha>/` into `decks/` the same way. Report the land count of each deck after the re-pin (it changes the mulligan picture).
- random-1 and random-2 keep their versions unless the new surface changes what they do; if the golden records change, the commit says why (new engine, new decks), with the old and new hashes.

## 2. The build
- **`bot-v1` `1.0.0`** as `docs/BOT_V1.md` describes, with the five corrections of `PLAY-2026-12-05-bot-v1-review.md` made in that file in the same slice. A pure decision core (view, facts, preview function in; answer out) so the §9 scenario tests need no faked engine state.
- **`profiles/default.json`** `default@1.0.0`, exact shape as §3, role table covering the re-pinned decks (new cards the re-pin brings get their roles; an activation not in the table stays `never`).
- **Combat only through the engine's preview.** Write against the shape the engine shipped; where it differs from the shape assumed in §5, follow the engine and list each difference in the report. No damage, first strike, bushido, lethal or blocking-legality computation in Play.
- **Tests:** every scenario in §9, each also an in-game check over seeded games that replays from the log (P4); plus the review's conditions: the role-coverage check (every offered `ActivateAbility` has a role or is an equip; target requests for default-`spell` cards counted, zero on the pinned decks), the mulligan-after-bottoming test, and the profile hash pin.
- `--profile <file>` on the runner (default `profiles/default.json`); `docs/RECORD.md` gains the `profile` line (§7). No new record key, so `play-record/2` stays. Play version **0.2.0**.

## 3. The finish-line run (CI workflow, Linux)
- bot v1 against three random-2, 1,000 games, bot v1 rotated through the four deck seats (250 each), the cap 60 turns per player. Report: win rate with a 95% Wilson range, overall and per deck; capped games count as non-wins. **Bar: ≥ 70%.**
- **Slow-game line:** the share of those games past 25 turns per player (bar ≤ 5%), and the same share for the games bot v1 won (random-2 opponents are slow; the reviewer judges a miss).
- `rejections == 0` for bot v1 in every game (P5); every replay matches (P4).
- The cross-OS determinism run as now, with bot v1 in one seat: records byte-identical on Windows and Linux (P3).
- Games per second for bot v1 games, and preview calls per game (mean, max).
- The coverage counts of §2.

## 4. For the user
The runner writes a short text summary per game from the log: each turn, who played what, attacks and blocks, life changes, who lost and how. Commit three (seeds 0, 1, 2 of the finish-line run) under `reports/` and link them in the report. If a summary shows play that doesn't look like Magic, say so; don't tune silently.

## 5. Report
Starts with `git log -3 --oneline` and `git status --short`. The PR link, its head SHA and the CI line (both systems, and the finish-line run). The numbers of §3, each against its bar, passed or failed in plain words. Mistakes and failures (the user's standing rule). Anything the engine is missing or does wrong, in the last section, for the reviewer to carry to the engine.
