<!-- budget total=5000 preamble=300 -->
# HANDOFF (State)

Replaced each slice. Full text of older items: `docs/archive/handoff-archive.md`, block "2026-12-27 trim".

## State <!-- budget 1100 -->
- **Version:** play 0.22.0 (Repeat; no friends zip yet).
- **Repeat:** `Loop.cs`; bots never propose.
- **Resolve all:** `Resolve.cs` (only Pass, stops listed there; `ResolveTests.cs`); engine `PreviewStack`; no redraw in a run.
- **Card art:** `CardArt.cs`, app data (P7).
- **Pins:** engine 0.3.95 (`engine/0.3.95/PLAYER_API.md`); decks compiler `af253b9`, 303 of 305 lines (two banding
  lands are basics).
- **Agents:** random-1 and random-2 1.10.0; bot-v1 1.12.0, `default@1.12.0` (`docs/BOT_V1.md` §24), is what the page
  plays as Normal; bot-hard 1.1.0 (`docs/BOT_HARD.md`) as Hard. Mulligan: 7 with 2-6 lands and a spell (user).
- **Seeds:** 2000-2999 practice; judging used 0-999, 5000-18999, 100000-101999; `ci.yml` next 19000.
- **CI parts:** `rest`, `games`, `bot`, `menus`, `coverage`.
- **Records:** play-record/2, play-summary/4, play-join/1 (`docs/RECORD.md`); goldens `tests/golden/`.
- **Windows build:** artifact `mtg-play-<version>-windows`, only when all `verify-windows` jobs pass
  (`.claude/skills/verify`).

## Open items <!-- budget 2900 -->
- Fix what the user finds in the test build (bug-report files) first.
- **O-34** bot-hard 1.1.0 won 509 of 1,000 (goal 50%, met narrowly); Slow Samurai and Vrondiss are the weak seats.
  "Never more than 3 s" held one game at a time, fails on a busy machine. Details: `reports/2027-01-02-394d8dc.md`.
- Screen: check a change with `tools/verify/screen.mjs`. The first row of "Your move" is full at Large text.
- Check: Cultivate's second question showed name buttons, not cards (seen on 0.17.0).
- Engine ask: price on each castable card with each adjustment's source; hover shows printed cost only.
- Engine asks (card picker): a name per kind in a library look's groups; where the untaken cards go, as a field.
- Engine ask (play speed): whether an item that left the stack resolved, fizzled or was countered.
- Engine ask: Outpost Siege's Khans or Dragons choice is not in the view (`Chosen`).
- **O-14** A saved game without a bug report can't be replayed (record holds no decisions). A bug report from before
  0.13.0 can only be replayed by hand.
- **O-12** Engine asks: (a) what other players did between your decisions, (c) a target count on target requests.
- **O-20** Log gaps (who caused a change, hidden reasons, exile owner) wait on engine asks.
- **O-21** Another player's search with nothing found isn't logged (engine: no search event).
- **O-6** Menace retry keys on the engine's message text (no structured reason).
- **O-8** random-2 skips free non-mana activations (fetch lands): next random-2 minor, when ruled.
- **O-9** random-1's ward guard drops every cast while ward is out; change when ruled.
- **O-13** No "start over" mid-game; some request forms are tested only on constructed requests.
- **O-22** Some cancelable prompts untested live; a spell may show dimmed though a target makes it payable.
- **O-23** Engine: Soulcleaver equip offered forever (seed 10, commander never a target); to relay.
- **O-25** Activated abilities have no description, so bot-v1 roles for them are set to never (`docs/BOT_V1.md` §8, §12).
- **O-26** bot-v1 asks open: other-seat attack previews unused; no "enters tapped" fact, no ability description.
- **O-27** PR 19 review F3 (slow menu test) and F5 (engine-error path) carried.
- **O-29** Seeds 7349 and 7433 ran past 1 hour on engine 0.3.66; not re-run.
- **O-33** bot-v1 can think long on a huge board (58 s rigged, 16 s real); in Known problems.
- Screen: on a very full board with Large text, opponents' panels show only facts and mana until scrolled.
- **O-11** Decks play many lands; mulligan dial `keep7MaxLands` 6 stays until the user rules.
- Engine ask: graveyard order (CR 404.3). Untried by machine: SmartScreen, Explorer unzip, a PC without Edge.
