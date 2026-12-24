# Play 0.5.0: the early Windows build (engine 0.3.60, decks 7a002ab)

```
5920f94 play 0.5.0: tests for decks 7a002ab; Norn's Annex listed as a known fault; the app stops at 4 GB instead of filling the PC
1788fbc verify: Tab then Enter cannot press a fenced button; say more when the game leaves the table
f3927a3 play 0.5.0: double-strike page game is dain seed 50 on decks 7a002ab
git status --short: (clean at 5920f94)
```

**No ruling**: the coordinator's brief for Sir's target 4, second part. PR 20.

## Result
- Re-pinned to engine 0.3.60 (PlayerApi 1.16.0) and compiler decks 7a002ab (compiler PR 25). Supported distinct
  non-basic cards: dain 69/79, frodo 65/76, slow_samurai 59/73, vrondiss 57/77. No deck card dropped out on 0.3.60.
- The page and both bots answer the new questions: look at the top cards, choose a colour or creature type,
  alternative cost, proliferate, and "pay or be countered".
- Bar and hand stay on screen. PR 19 review: R1-R6 handled.
- play 0.5.0, random agents 1.4.0, bot-v1 1.3.0 with `default@1.3.0`.
- The build to hand out is the `mtg-play-windows` artifact of the clean `verify-windows` run on PR 20's head.

## Known fault (engine, not fixed here)
With **Norn's Annex** (frodo) and many attackers, `GameEngine.RequestAttackCost` calls `ManaCost.Resolutions()`, which
lists every way to pay {W/P} per attacker (2^attackers), and runs out of memory. Seen at about 10 GB from a local run of
seed 7389 and in seed 7349. It is listed in the app ("Cards not working yet") and in READ ME.txt. "Roughly 20 or more
creatures" there is an estimate, not measured. The app now caps its heap at 4 GB so it fails instead of filling the PC.
A throwaway test ran the app's server out of memory under a 1 GB cap: the bug report still saved the seed, log and
answers. The Norn's Annex board itself was not reached in the app.

## Evidence
- **Finish line, run once on PR open at f3927a3 (judging seeds 7000-7999): FAILED.** Shards 0, 1, 4, 5, 6, 7 passed
  (750 games). Shard 3 (7375-7499) and shard 2 (7250-7374) died on the runner, so there is **no joined win rate**.
  Not rerun: the games are fixed by their seeds. Local reruns one game at a time: 7389 and 7349 run out of memory in
  `RequestAttackCost`; 7433 dies the same way at a 4 GB cap, through the bot's block preview (found by the PR reviewer, not rerun here); 7333, 7439, 7479,
  7491 passed a time limit (120 or 300 s), cause not checked.
  https://github.com/Natheddai/mtg-play/actions/runs/51603878196
- On the same head, `build-test-run` failed 3 of 128 tests on both systems (deck sums listed SOURCE.txt; seed 3 had no
  combat damage on the new decks; v1.1 practice seeds no longer met R1). Fixed: the sums test names its five files,
  seed 4, seeds 2107, 2111, 2319, 2323. The double-strike page game is now dain seed 50.
- On the same head, `verify-windows` finished all four games with 0 engine crashes and 1 fault, "back on the start
  page mid-game". Likely cause (not proven): the script's Tab then Enter pressed a fenced button. Fenced now.
- `verify-windows` at 485cb4c: 3 of 4 games finished; in the frodo game **the player could not choose a graveyard card**
  for Forge Anew, a real fault of the page (also for cards in exile or another command zone: the option had neither a
  clickable card nor a button; it was there before this PR). Fixed: such a choice now has a button on the bar. Checked
  with a throwaway browser script (graveyard and exile) and one local verify game; the other verify fault ("game not
  finished") followed from it.
- `verify-windows` at a564bf7: one fault, a card's menu closed by itself in the second window. The page redrew on
  coming back to a window and closed menus; it now redraws only when the server's state changed.
- `verify-windows` at 26b5971: the same fault again; that change was not the whole answer. The script clicked its
  out-of-date first window without switching to it: the click's own focus redraws the page to the newer game and closes
  the menu it had just opened. Reproduced with a throwaway script (click at once: menu gone; switch, then click: menu
  stays). The script now switches first. For a person the cost is one click on an out-of-date window: the menu closes,
  or a stale answer is refused in words ("already answered"), and the next click works.
- Final CI and `verify-windows` results: the checks on PR 20's head.

## Findings and skips
- Long games got slower on 0.3.60 than on 0.3.52 in a few seeds (about 6 ms a step against 2.5 ms in a small sample).
- Engine refusals the page shows in words during verify: paying with too few mana, attack costs that can't be paid.
- Not fixed: reload after New game shows the finished game; PR 19 review F3 and F5.
- `chain_reaction` has no profile row, so the bot may clear its own board.
- Unchecked by any machine: SmartScreen, unzip by Explorer, a PC without Edge, the look on Sir's screen.
