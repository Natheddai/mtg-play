# Play ruling — bot v1.1: lift the Vrondiss seat, judged on fresh games

Date: 2026-12-17 · **Builder model: Sonnet. Reviewer: Sonnet** (START §10.1). Roadmap: **milestone 2**, its last slice. After it, work stops for the user.

**In plain terms:** bot v1 won 698 of 1,000 games (69.8%), two short of the 70% bar; as Vrondiss it won only 46%. The user chose one small slice to improve how the bot plays (user, 2026-12-17: "Do the Vrondiss slice"). The bot learns from one set of practice games, and is then judged on 1,000 games it has never played.

**Goal:** bot v1 wins ≥ 70% of 1,000 fresh games, with a better Vrondiss seat, by general play rules, not by fitting the test games.

## 0. Branch and first commits
Fresh branch from `origin/main`. First commit: this ruling verbatim to `rulings/`. No re-pin: engine 0.3.41 and decks `cfe9a2f` stay.

## 1. Seeds, fixed now (the core of this slice)
- **Practice seeds 2000–2999** (1,000 games, the finish-line setup: bot v1 against three random-2, rotated 250 per deck seat, 60 turns per player). Use them as much as you like to find why the Vrondiss seat loses and to try changes.
- **Judging seeds 5000–5999**, same setup. Run them **once**, with the final bot, in CI. Never run, read or summarize them before the bot's code and profile are final; never change the bot after seeing them. If you break this, say so in the report: the result then does not count.
- Also report, without changing anything for it, the old finish-line seeds 0–999 with the final bot.

## 2. Diagnose first, in writing
Before changing code, add a short section to `docs/BOT_V1.md` ("v1.1: the Vrondiss seat"): from the practice games, what bot v1 does as Vrondiss that loses games (with counts, and two or three game summaries from practice seeds as examples), and the rule changes you will make. Read the cards' facts from the deck file and the engine surface; don't rely on memory of the cards. No stop for go-ahead: the reviewer reads the diagnosis and the code together.

## 3. Rules for the changes
- **General rules, no deck or card branches in code.** A change must make sense for any deck (for example how the bot values tokens, holds back blockers, or uses an ability it was not using). Role rows in the profile may change for specific cards, as before; say which and why.
- `bot-v1` **1.1.0**; profile `default@1.1.0`; Play version bump. Keep the equip guard (O-23). Same previews limit (128).
- If no general rule helps, say so plainly and stop: an honest "no gain found" with the diagnosis is a valid result.
- Tests: one scenario test for each rule change (hand-built board through the stub preview, plus an in-game check over practice seeds that replays from the log, P4). Test 21 still holds. All existing tests stay green.

## 4. The judging run (CI, Linux)
The finish-line workflow on seeds 5000–5999 (shards as now): win rate with 95% Wilson range, overall and per deck; capped games are non-wins. **Bar: ≥ 70% overall.** Also report the practice-seed and old-seed results, preview counts, and games per second.

## 5. Report and stop
As step 2b's report, plus: the diagnosis summary, each rule change with its practice-seed effect, and a plain statement that seeds 5000–5999 were run once, after the bot was final. Open the PR, then stop: this slice ends milestone 2, and work waits for the user.
