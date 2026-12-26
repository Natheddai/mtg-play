<!-- budget total=10000 preamble=400 -->
# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`. Older text: `docs/archive/handoff-archive.md` (history; read a block only when a line here points at it).

## State <!-- budget 2000 -->
- **Version:** play 0.7.0, PR 22 (the test build).
- **Current ruling:** `rulings/play/PLAY-2026-12-24-test-build.md`.
- **Windows build:** artifact `mtg-play-windows` of a clean `verify-windows` run (`.claude/skills/verify`); the app's
  heap stops at 4 GB (`src/MtgPlay.Ui/runtimeconfig.template.json`).
- **Engine pin:** 0.3.70, `PlayerApi` 1.25.0 (`engine/0.3.70/PLAYER_API.md`).
  **Decks pin:** compiler `8bfadfb` (`decks/`), 279 of 305 deck lines. `tests/fixtures/decks-0.6.0/` feeds one test.
- **Agents:** random-1 and random-2 1.5.0, human (version = play version), **bot-v1 1.4.1** with profile
  `default@1.4.1` (`docs/BOT_V1.md` §16). Finish line met: 940 of 1000 on 11000-11999.
- **Seeds:** practice 2000-2999 (free); 11000-11999 judged on PR 22 (also the CI default: name a fresh range next time);
  10000-10999, 9000-9999, 8000-8999, 7000-7999, 6000-6999, 5000-5999 and 0-999 used. CI runs the finish line only on
  `workflow_dispatch` or a PR's `opened`. A ruling that changes the bot names a fresh judging range.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2, summary play-summary/4, join play-join/1 (`docs/RECORD.md`); goldens in `tests/golden/`.
- **Last evidence:** `reports/2026-12-26-3bfb4b6.md`.
- Interface, way of working, caps, workflows and toolchain notes: archive block "2026-12-17, from 5860fb9".

## Open items <!-- budget 5500 -->
- **O-14** (playtest 2026-12-10) The saved record line holds no decisions. A bug report (0.4.0) does (the human's
  answers, which replay the game); a game without a report still can't be replayed.
- **O-21** (0.1.11) A search that finds nothing gets no log line ("The search found no matching card.", ruling §2.11):
  `GameLog` compares views after each engine step and can't tell a search's shuffle from any other shuffle. Needs a
  search event on the surface (O-12a) or a cheaper signal.
- **O-1** Baselines (0.1.12, engine 0.3.40, decks 87975a7, 100 games, seed 0): random-1 ×4 96% won at 60 per player;
  random-2 ×4 99%; random-2 vs three random-1, rotated, **all seats 88.25%**. bot-v1 0.9.0 (combat stand-in) seat 0 vs
  three random-2: 41 of 100. **bot-v1 1.0.0 finish line** (0.2.1, engine 0.3.41, decks cfe9a2f, 1,000 games, rotated,
  60 per player): 698 of 1000 = 69.8% (66.9-72.6%); vrondiss 46.0%. **bot-v1 1.1.0** (0.2.2), same setup: old seeds
  0-999 774 (77.4%), practice 2000-2999 764 (76.4%, 1.0.0: 707), **judging 5000-5999 784 (78.4%, 75.7-80.8%): bar
  met**; vrondiss 153 of 250 judged. No capped games.
- **O-20** (UI-2) The log can't show who caused a change, the order inside one engine step, hidden reasons, prevented
  damage, tapping, or an exiled card's owner (engine: exile `CardView` has no owner). Waits on O-12a and that owner
  field. Log kinds not reached by the pinned decks: exiled from the battlefield, battlefield to command zone, exile
  added/left, put into a hand other than by drawing, poison, left the game.
- **O-6** The menace retry keys on the engine's message text; the engine has no structured rejection reason.
- **O-8** The engine's mana-ability flag (PlayerApi 1.5.0) now drives the page's auto-pass and bot-v1's role table.
  random-2 still takes an `ActivateAbility` only when it needs a plan, so it skips free non-mana activations (fetch
  lands, Commander's Sphere's sacrifice): the next random-2 minor, when ruled.
- **O-9** `TargetsRequired` (PlayerApi 1.5.0) is used by bot-v1's removal ward guard. random-1's ward guard still leaves
  out every cast while ward is out; ChooseCopyTargets counts the copied spell's targets on the stack. Ruled (slice 3
  review): random-1 stays 1.0.1 until a deck with ward or a target count arrives (the count has now arrived).
- **O-12** Interface engine asks (from UI-1): (a) what the other players did between your decisions (seat-filtered
  events, `PLAYER_API.md` §3); (c) a target count on target requests (O-9; the page lets you pick 1..all and the
  engine judges); (e) per-id sentences for ordering arrived in PlayerApi 1.24.0 and are shown. (b) card ids in searches and (d)
  ability sentences arrived in PlayerApi 1.3.0 and are used from 0.1.11.
- **O-13** UI-1 has no "start over" while a game runs (restart the program, or concede first). Kinds never met in 100
  random-2 games but given a form anyway: AbilityCostChoice, ChooseCopyTargets, ReplacementOrder, EntryChoiceRequest.
  §2 forms the pinned decks never reach (tested on constructed requests): entry choices, mana combinations, ByRule or
  HybridAs allocations, hybrid costs, tagged piles, chosen type or colour, back face up.
- **O-22** (0.1.12) Cancelable prompts the pinned decks never reach with the page's bold seat (Back tested on
  constructed requests only): a cast's `TargetSelectionRequest`, `AbilityCostChoiceRequest`,
  `AbilityManaPaymentRequest`. Reached and tested live: `ManaPaymentRequest`, `ManaSourcesRequest`,
  `AbilityTargetsRequest`. Engine O-50: a spell that a target could make cheaper may show dimmed although some target
  pays; pressing it still starts the cast.
- **O-23** (0.2.0) Engine, seed 10 of the bot run: with all lands tapped, Tarrian's Soulcleaver's equip was offered as
  payable again and again, and Dáin (the commander, untapped) was never among its targets. bot-v1 equips each
  Equipment once a turn now; the engine side is for the user to relay.
- **O-25** (0.2.1) Decks cfe9a2f add Path of Mettle // Metzali's back-face abilities; with no description of what an
  activated ability does (O-10's ask 5, `docs/BOT_V1.md` §8), profile `default@1.0.1` sets both to never. Vrondiss's
  low win rate was combat, not roles (`docs/BOT_V1.md` §12, bot v1.1): still the weakest seat (58.8% on practice).
- **O-26** (0.2.1) BOT_V1 asks still open from O-10 (closed): 3b's other-seat attack previews are not used; ask 4 (no
  "enters tapped" fact) and ask 5 (no ability description; bushido absent from `Keywords`).
- **O-27** Not fixed: after New game a reload shows the finished game. PR 19 review F3 (slow menu test) and F5
  (engine-error path) still carried.
- **O-29** (0.6.0) Seed 9757 (bot-v1 + 3 random-2, rotated, 60 per seat) does not finish: over 2 hours, ~380 MB, still
  playing in stack samples (`PriceActions`, `WalkKeywords`, `Selectors.Matches`). For the engine project to look at; 7349
  and 7433 also ran past 1 hour on 0.3.66.
- **O-3, O-19, O-28:** settled or unchanged; text in the archive block "2026-12-25, from 97b5114".
- **O-30** (0.7.0) Fixed: every check a pull request starts ends within 40 minutes (side-by-side jobs in `ci.yml` and
  `verify-windows.yml`; `--part`/`--slice` on the test runner). A new test lands in `rest` unless `PartOf` names it.
  The cause of the slow games was Play asking `PlayerSeat.CardFacts` on every use, and the engine (0.3.70) builds the
  seat's whole view per call: use `SeatFacts`. Engine ask: make `CardFacts` cheap.
- **O-11** Decks cfe9a2f play 68-78 lands of 99 (stand-ins included; 87975a7: 85-90). Mulligan dial `keep7MaxLands` 6
  stays until the user rules on it.

## Next <!-- budget 1200 -->
- Fix what the user finds in the test build (bug-report files).
- **O-29:** the game that does not finish.
- Untried by any machine: SmartScreen, unzip by Explorer, a PC without Edge, the look on the user's screen.
