# Play ruling — bot v1, step 2a: everything but combat, now

Date: 2026-12-17 · **Builder model: Sonnet** (START §10.1: Play work is outside the risky engine areas; this replaces the "Opus" in `PLAY-2026-12-05-bot-v1-step2.md`). **Reviewer model: Sonnet.** No written walkthrough: the design is approved (`docs/BOT_V1.md`, `PLAY-2026-12-05-bot-v1-review.md`). Roadmap: milestone 2.

**In plain terms:** the user asked on 2026-12-17 to start the next bot now. Bot v1's attacks and blocks wait for the engine's combat preview (not built yet, PlayerApi 1.5.0), so this slice builds the rest of bot v1 now: mulligans, lands, casting, the commander, equipment, triggers, targets, search and discard, the profile file, and the tests that need no combat. Combat and the 1,000-game finish-line run come in step 2b, after the preview.

## 0. Who and where
- **Carried by the Play part B builder thread, on its part B branch, after part B's own work is pushed and its PR is open** (`PLAY-2026-12-12-repin-0.3.39.md` part B). Same branch, same PR, no second branch: part B is not reviewed or merged alone (REVIEWER_STATUS Next 3).
- First commits, verbatim to `rulings/`: `PLAY-2026-12-05-bot-v1-review.md`, `PLAY-2026-12-05-bot-v1-step2.md` (background; its §1 re-pin, §3 run and combat parts are step 2b), this ruling, and `PLAY-2026-12-17-credit-rules.md` if part B has not committed it.
- **No re-pin.** Engine 0.3.40 and the decks part B pinned stay (START §10.4). The one re-pin is in step 2b, to the engine that carries the preview.

## 1. The build (from `PLAY-2026-12-05-bot-v1-step2.md` §2, minus combat)
- **`bot-v1` `0.9.0`**: `docs/BOT_V1.md` §1–§4 and §5 except attacking and blocking, as a pure decision core (view, facts, preview function in; answer out). The five corrections of the review ruling are made in `docs/BOT_V1.md` in this slice.
- **Combat stand-in, declared and deterministic (draws nothing, so test 21 holds):** `DeclareAttackersRequest`: every offered attacker except the commander attacks the defender chosen by `docs/BOT_V1.md` §5 step 1 (or the next opponent it can attack, in request order). `DeclareBlockersRequest`: no blocks. One switch that step 2b replaces. No damage, first strike, bushido, lethal or blocking-legality computation in Play (unchanged). The preview function is an interface with no engine behind it yet; the §9 combat tests are written against a stub and stay marked pending until 2b.
- **`profiles/default.json`** `default@1.0.0` as `docs/BOT_V1.md` §3, roles covering the pinned decks; `--profile <file>` on the runner; `docs/RECORD.md` gains the `profile` line. No new record key (`play-record/2`). Play version **0.2.0**.
- **Tests:** `docs/BOT_V1.md` §9 tests 1–9 and 16–23 (21 and 23 over seeded games with the stand-in), each also an in-game check that replays from the log (P4); the role-coverage check and the mulligan-after-bottoming test of the review ruling; the profile hash pin. Tests 10–15 land in 2b.
- **Game summaries:** the runner's per-game text summary (step 2 §4). Commit three (seeds 0, 1, 2 of a 100-game run of bot v1 against three random-2) under `reports/`; say plainly in each that combat is still a stand-in.
- Play's state-budget ruling (`PLAY-2026-12-17-credit-rules.md`) rides along if part B has not done it.

## 2. Gates and stop
Suite green on Windows and Linux, `docs-lint` and the state-budget check green, cross-OS records byte-identical with bot v1 in one seat (P3), `rejections == 0` for bot v1 over a 100-game run (P5). Push, keep the one PR open (title says part B + bot v1 step 2a), wait for CI on its head. **Then stop**: the reviewer reviews this PR (part B + step 2a) as it stands (user, 2026-12-17: "Review after 2a"). Step 2b is a later PR on a fresh branch from `main`.

## 3. Report
Starts with `git log -3 --oneline` and `git status --short`. The PR link, head SHA, CI line. Win rate of the 100-game run with a 95% Wilson range, labelled "combat still a stand-in, not the finish line". Games per second. Role-coverage counts. Mistakes and failures. Anything the engine is missing, in the last section.
