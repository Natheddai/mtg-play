<!-- budget total=10000 preamble=400 -->
# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`. Older text: `docs/archive/handoff-archive.md` (history; read a block only when a line here points at it).

## State <!-- budget 2000 -->
- **IN PROGRESS, P6** (`rulings/PLAY-2026-12-23-p6-repin-0.3.52.md`), branch `claude/project-thread-9e6wdz`, no PR yet. Code and tests in; what is left is in "Next".
- **Version:** play 0.2.3. **Code head:** `4f58110` on `claude/project-thread-dic2ci` (the open PR); `main` `a395c79`
  = play 0.2.2 (bot v1.1, milestone 2 met).
- **Current ruling:** `rulings/PLAY-2026-12-17-finish-line-opened.md` (done; stop for review), with the state rules
  `PLAY-2026-12-17-credit-rules.md`. No Windows zip since 0.1.11
  (user, 2026-12-17: wait for a larger update).
- **Engine pin:** 0.3.41, `PlayerApi` 1.5.0 (combat preview; `engine/0.3.41/PLAYER_API.md`).
  **Decks pin:** compiler `cfe9a2f` (`decks/`): dain, frodo, slow_samurai, vrondiss.
- **Agents:** random-1 1.2.0, random-2 1.2.0, human (version = play version), **bot-v1 1.1.0** with profile
  `default@1.1.0` (combat through the engine's previews; `docs/BOT_V1.md` §10-§12).
- **Seeds:** practice 2000-2999 (free); judging 5000-5999 used up (this PR's open re-ran it: 784 again, same per deck);
  old 0-999. CI runs the finish line only on `workflow_dispatch` (names its first seed) or a PR's `opened`. Every ruling
  that changes the bot names a fresh judging range and sets it as the PR default in that change.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2, summary play-summary/4, join play-join/1 (`docs/RECORD.md`); goldens in `tests/golden/`.
- **Last CI:** in `reports/2026-12-17-4f58110.md`.
- Interface, way of working, caps, workflows and toolchain notes: archive block "2026-12-17, from 5860fb9".

## Open items <!-- budget 5500 -->
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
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
- **O-19** No screenshot of the page can be taken in the build workspace (no headless browser; the Playwright
  download is blocked; don't install tools to work round it). UI-2 used the ruling's fallback: a page test per
  screenshot, and the user's Windows try as the visual check.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-6** The menace retry keys on the engine's message text; the engine has no structured rejection reason.
- **O-8** The engine's mana-ability flag (PlayerApi 1.5.0) now drives the page's auto-pass and bot-v1's role table.
  random-2 still takes an `ActivateAbility` only when it needs a plan, so it skips free non-mana activations (fetch
  lands, Commander's Sphere's sacrifice): the next random-2 minor, when ruled.
- **O-9** `TargetsRequired` (PlayerApi 1.5.0) is used by bot-v1's removal ward guard. random-1's ward guard still leaves
  out every cast while ward is out; ChooseCopyTargets counts the copied spell's targets on the stack. Ruled (slice 3
  review): random-1 stays 1.0.1 until a deck with ward or a target count arrives (the count has now arrived).
- **O-12** Interface engine asks (from UI-1): (a) what the other players did between your decisions (seat-filtered
  events, `PLAYER_API.md` §3); (c) a target count on target requests (O-9; the page lets you pick 1..all and the
  engine judges); (e) per-id sentences for trigger and replacement ordering (A-4). (b) card ids in searches and (d)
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
- **O-11** Decks cfe9a2f play 68-78 lands of 99 (stand-ins included; 87975a7: 85-90). Mulligan dial `keep7MaxLands` 6
  stays until the user rules on it.

## Next <!-- budget 1200 -->
- **P6 left to do:** (1) `§2.7 menus, live` (30 random-2 games) ran past 560 s on a busy machine: let CI judge it, or
  time it alone. (2) Practice run, seeds 2000+, bot-v1 vs 3 random-2: no agent error before the PR opens (judging
  seeds 6000 run once, on open); take 2-3 whole-game summaries from it. (3) `docs/BOT_V1.md` (1.2.0: scry, profile
  `default@1.2.0` rows), `README.md` (Quit, own window), report, this file. (4) Open the PR; win rate and slow-game
  share come from the CI finish-line run.
- **Deviations to report:** bot-v1 never reads its stream, so its source / chosen objects / Min targets are first
  in engine order, not seeded. Unaffordable attack taxes: agents ask `PreviewCombat` and drop costed attackers
  (`AttackCosts.cs`). UI-3 window is untested on real Windows. `cloudshift`, `rile` are `protect` (never cast).
- **Tests:** full run on the first re-pin had 12 failures, each then fixed and re-run alone except `§2.7 menus, live`
  and `bot-v1 v1.1` after the last profile rows. 11 new tests in `P6Tests.cs` pass. Page-game seed is now 14.
