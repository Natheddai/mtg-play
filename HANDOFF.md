<!-- budget total=5000 preamble=300 -->
# HANDOFF (State)

Replaced each slice. Full text of older items: `docs/archive/handoff-archive.md`, block "2026-12-27 trim".

## State <!-- budget 1100 -->
- **Version:** play 0.12.0 (screen A: new table and plain cards, `docs/SCREEN.md`; no friends zip until all planned
  work is in).
- **Pins:** engine 0.3.85 (`engine/0.3.85/PLAYER_API.md`); decks compiler `af253b9`, 303 of 305 lines (two banding
  lands are basics).
- **Agents:** random-1 and random-2 1.7.0; bot-v1 1.8.0, `default@1.8.0` (`docs/BOT_V1.md` §20), is what the page plays.
  Mulligan keeps 7 with 2-6 lands and a spell while decks have many stand-ins (user, 2026-12-05).
- **Seeds:** 2000-2999 practice; 0-999 and 5000-15999 used by judging; name a fresh range (16000 on) next time.
- **CI parts:** `rest`, `games` (slow real games and the 100-game run), `bot`, `menus`, `coverage`.
- **Records:** play-record/2, play-summary/4, play-join/1 (`docs/RECORD.md`); goldens in `tests/golden/`.
- **Windows build:** artifact `mtg-play-<version>-windows`, only when all `verify-windows` jobs pass
  (`.claude/skills/verify`).

## Open items <!-- budget 2900 -->
- Fix what the user finds in the test build (bug-report files) first.
- Screen: check a change with `tools/verify/screen.mjs`. Left for screen C: opponents' mana, "In effect now".
- **O-14** A saved game without a bug report can't be replayed (record holds no decisions).
- **O-12** Engine asks: (a) what other players did between your decisions, (c) a target count on target requests.
- **O-20** Log gaps (who caused a change, hidden reasons, exile owner) wait on engine asks.
- **O-21** A search with nothing to take, or another player's, isn't logged (engine: no search event).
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
- Auto-pass complaint (2026-12-31) not reproduced as a fault; stopping for plain sacrifice-draws is a user question.
- Bots always name "Advisor" for as-enters creature types (Herald's Horn and similar).
- **O-11** Decks play many lands; mulligan dial `keep7MaxLands` 6 stays until the user rules.
- Engine ask: graveyard order (CR 404.3). Untried by machine: SmartScreen, Explorer unzip, a PC without Edge.
