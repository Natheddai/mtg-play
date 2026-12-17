<!-- budget total=10000 preamble=400 -->
# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`. Older text: `docs/archive/handoff-archive.md` (history; read a block only when a line here points at it).

## State <!-- budget 2000 -->
- **Version:** play 0.2.0. **Code head:** `3e3aa2a` on `claude/project-thread-m5msp8` (mtg-play PR 13: part B of
  `PLAY-2026-12-12-repin-0.3.39.md` plus bot v1 step 2a, one review); `main` `18001a7` = play 0.1.11.
- **Current ruling:** `rulings/PLAY-2026-12-17-bot-v1-step2a.md` (done; stop for review), with the design review
  `PLAY-2026-12-05-bot-v1-review.md` and the state rules `PLAY-2026-12-17-credit-rules.md`. No Windows zip of 0.1.12 or
  0.2.0 (user, 2026-12-17: wait for a larger update).
- **Engine pin:** 0.3.40, `PlayerApi` 1.4.0 (`engine/0.3.40/`; reference `engine/0.3.40/PLAYER_API.md`).
  **Decks pin:** compiler `87975a7` (`decks/`): dain, frodo, slow_samurai, vrondiss.
- **Agents:** random-1 1.2.0, random-2 1.2.0, human (version = play version), **bot-v1 0.9.0** with profile
  `default@1.0.0` (`profiles/default.json`, hash pinned by a test; `docs/BOT_V1.md` §10 lists what step 2a settled).
  Its combat is a stand-in (all but the commander attack, no blocks) until step 2b.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2, summary play-summary/3 (`docs/RECORD.md`); goldens in `tests/golden/`.
- **Last CI:** in `reports/2026-12-17-3e3aa2a.md`.
- Interface, way of working, caps, workflows and toolchain notes: archive block "2026-12-17, from 5860fb9".

## Open items <!-- budget 5500 -->
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
- **O-21** (0.1.11) A search that finds nothing gets no log line ("The search found no matching card.", ruling §2.11):
  `GameLog` compares views after each engine step and can't tell a search's shuffle from any other shuffle. Needs a
  search event on the surface (O-12a) or a cheaper signal.
- **O-1** Baselines for the bot v1 ruling (0.1.12, engine 0.3.40, agents 1.2.0, decks 87975a7, 100 games per run, seed
  0; 0.1.11 in brackets): random-1 ×4 wins 96% at 60 per player [96%] (median 35 [35], p95 51 [51]), 89% past 25 turns
  [89%]. random-2 ×4: 99% won [99%], median 19 [19], p95 36 [39], 21% past 25 [20%]. random-2 vs three random-1,
  random-2 rotated through every seat: seat 0 91% [88%], seat 1 87% [87%], seat 2 90% [90%], seat 3 85% [85%];
  **all seats 88.25% [87.5%]**. Compare bot v1 with the all-seat number only. bot-v1 0.9.0 (step 2a, combat stand-in)
  in seat 0 vs three random-2, seed 0: 41 of 100 (95% 32-51%).
- **O-20** (UI-2) The log can't show who caused a change, the order inside one engine step, hidden reasons, prevented
  damage, tapping, or an exiled card's owner (engine: exile `CardView` has no owner). Waits on O-12a and that owner
  field. Log kinds not reached by the pinned decks: exiled from the battlefield, battlefield to command zone, exile
  added/left, put into a hand other than by drawing, poison, left the game.
- **O-19** No screenshot of the page can be taken in the build workspace (no headless browser; the Playwright
  download is blocked; don't install tools to work round it). UI-2 used the ruling's fallback: a page test per
  screenshot, and the user's Windows try as the visual check.
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.
- **O-6** The menace retry keys on the engine's message text; the engine has no structured rejection reason.
- **O-8** Engine ask: no mana-ability flag on `AvailableAction` (0.1.11's auto-pass reads the 1.3.0 sentence instead). random-2 takes an `ActivateAbility` only when it needs
  a plan, so it skips free non-mana activations (fetch lands, Commander's Sphere's sacrifice). With the flag: the next
  random-2 minor.
- **O-9** Engine ask: no target count on the surface. The ward guard leaves out every cast while ward is out (wider than
  "targeted casts"); ChooseCopyTargets counts the copied spell's targets on the stack. Ruled (slice 3 review): random-1
  stays 1.0.1 until a deck with ward or a target count arrives.
- **O-10** Bot v1 step 2b (attacks, blocks, tests 10-15, 1,000 games) waits on engine ask 3 (combat preview, planned
  as PlayerApi 1.5.0) plus 3b (legal blockers per attacker; previews of other seats' attacks). New asks from the walkthrough: 4 confirmed (no "enters tapped" fact), 5 (no description of what an
  activated ability does; bushido absent from `Keywords`). See `docs/BOT_V1.md` §8.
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
- **O-24** (0.2.0) bot-v1 as Frodo won 0 of 12 in a smoke run: the tall style equips the commander, which the combat
  stand-in keeps home. Check again in step 2b.
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.

## Next <!-- budget 1200 -->
- Review of PR 13 (part B + bot v1 step 2a); no new work on this branch until it is merged.
- Bot v1 step 2b (`PLAY-2026-12-05-bot-v1-step2.md` §1, §3 and combat): a fresh branch from `main` after the engine's
  combat preview; re-pin, tests 10-15, 1,000 games.
- UI-3 (O-14) when ruled.
