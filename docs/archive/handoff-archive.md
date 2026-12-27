# HANDOFF archive

Append only: blocks are added at the end, never changed or removed. Read only when `HANDOFF.md` points at a block.

## 2026-12-17, from 18001a7 (main): O-15, closed in 0.1.12 (5860fb9), text as it stood

- **O-15** (playtest 2026-12-10) No way back out of a started cast or activation: the engine has no cancel in 0.3.39.
  0.1.11 asks "Start anyway / Back" before a dimmed action only. Part B (engine 0.3.40, `Cancelable`) closes it.

## 2026-12-17, from 5860fb9: HANDOFF.md whole, before the budget split

# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`.

- **Version:** play 0.1.12
- **Code head:** `f0c4224` (re-pin to engine 0.3.40, part B of `PLAY-2026-12-12-repin-0.3.39.md`, on `main` `18001a7` =
  play 0.1.11). Branch `claude/project-thread-m5msp8`, mtg-play PR (link in the report). This file and the report are
  the commit after it. Before it: 0.1.11 (part A, PR 12).
- **Current ruling:** `rulings/PLAY-2026-12-12-repin-0.3.39.md` (parts A and B done). Also committed this slice:
  `ENGINE-2026-12-12-a1ce72f-review.md` (its "For Play part B" section) and `PLAY-2026-12-12-cc4c06b-review.md`. The
  user asked (2026-12-17) for no Windows zip of 0.1.12: wait for a larger update. Next: UI-3 (O-14) when ruled. Bot v1
  step 2 (`PLAY-2026-12-05-bot-v1-step2.md`, on mtg-reviewer) still waits for the combat preview, which is planned as
  PlayerApi 1.5.0 (not in 1.2.0-1.4.0); it commits `PLAY-2026-12-05-bot-v1-review.md` first.
- **Way of working:** branch + pull request (`CLAUDE.md` from `rulings/play/CLAUDE.start.md`); the review thread
  merges after an approving verdict and green CI; the user decides direction and Magic rules. GitHub `protect-main`
  ruleset on `main` (pull request required, no force-push or delete).
- **Interface:** `src/MtgPlay.Ui` (`dotnet run --project src/MtgPlay.Ui -c Release`, `--port` default 5170,
  `--no-browser`): one game at a time, seat 0 human (`HumanAgent`, agentVersion = `PlayVersion.Current`), seats 1-3
  random-2, the other decks in the order dain, frodo, slow_samurai, vrondiss. Finished games append to
  `out/human-games.jsonl`. The runner's loop is `Runner.Session` (steppable); `Runner.PlayGame` is a Session with no
  external seat. From 0.1.10: a game log built by comparing the human seat's views after each engine step
  (`GameLog.cs`, `Session.AfterStep`; state JSON `log`), a combat panel, "Commander damage from you", clickable
  graveyard/exile with card text, §4b search wording ("Take none"), and Host/Origin/Content-Type checks on every
  request. From 0.1.11: the engine's sentences (menus, target prompts, searches; "(ability n)" only where two lines
  read the same), search and arrange options named by card, entry-choice and mana-combination prompts, tagged mana
  piles, hybrid costs, "Chosen:" and "back face up" tags. From 0.1.12: a Back button on every prompt the engine marks
  `Cancelable` (sends `CancelResponse`; the page returns to priority), "Sacrifice Treasure: add {W}" for sacrificing
  sources, a dimmed action starts at once and the engine's refusal ("Can't cast …") is shown as it is with the page at
  priority (part A's "Start anyway / Back" step is gone). Auto-pass (from 0.1.11, the user's playtest) skips an
  `ActivateAbility` whose sentence reads "<cost>: Add …" (Sol Ring, Arcane Signet, a Treasure); 0.1.12 dropped the
  Treasure exception (0.3.40's `Affordable` counts Treasures). Windows build: CI artifact `mtg-play-ui-windows`
  (framework-dependent); the user gets a self-contained zip in the project's shared folder (latest `mtg-play-0.1.11/`;
  none for 0.1.12, at the user's ask).
- **Engine pin:** 0.3.40, player surface `PlayerApi` 1.4.0 (`engine/0.3.40/`, from mtg-reviewer
  `relay/engine-player-0.3.40/`, a .NET 10 build). `engine/0.3.40/PLAYER_API.md` is the reference (its header lists
  every change since 1.1.1). 1.3.0's sentences and card ids and 1.4.0's `Cancelable` and `Sacrifices` are never
  serialized: a request read back from a log has them null or false; `CancelResponse` is logged (`"cancel"`).
- **Decks pin:** compiler `87975a7` (`decks/`, from mtg-reviewer `relay/compiler-decks-87975a7/`): dain, frodo (Frodo
  v2), slow_samurai, vrondiss. Stand-in copies: dain 47, frodo 44, slow_samurai 48, vrondiss 51.
- **Agents:** random-1 1.2.0, random-2 1.2.0 (from 0.1.11: they answer `EntryChoiceRequest` with one draw over the
  options, plus "none" when allowed, and a combinations `ManaChoiceRequest` with one draw over the combinations; both
  answer `ManaSourcesRequest` with the engine's `Suggested`. From 0.1.12: a refused target is followed by the other
  options in random order, no-ward first, then `CancelResponse` when cancelable (P5's follow-up exception; counted in
  `summary.json`); random-2 drops a plan whose next step or action the request no longer offers), human (the page; version = play version; auto-pass when
  `nothingToDo`). bot-v1 1.0.0 planned (`docs/BOT_V1.md`), not built.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2 (`docs/RECORD.md`; summary.json is play-summary/3: `targetRetries`, `cancels`). Golden:
  `tests/golden/records-seed0-2.jsonl` (random-1) and `records-random2-seed0-2.jsonl`, both at 15 turns per seat.
  The random-1 proof fixture (play 0.1.1's records) was retired at 0.1.6: the engine's games changed (CR 103.8c first
  draw, 601.2g targets), so "equal except engine and logDigest" no longer holds or means anything.
  The page's scripted games (seeds 0-2, first listed option) write `out/human-scripted.jsonl`, and the Treasure
  acceptance game (Frodo seed 0) writes `out/treasure-page.jsonl`; CI compares both across operating systems (not
  golden files).
- **Caps:** `--max-turns-per-seat` (default 60). Step cap default 10,000 and log cap 20,000 per 60 engine turns (40,000
  and 80,000 at four seats).
- **Workflows:** all three `permissions: contents: read`, actions pinned to commit SHAs (listed in the 0.1.10 report;
  bumps come with a ruling, no automatic updater), manual-run inputs via `env`, checked before use (agent names against
  `MtgPlay.Cli agents`).
- **Last CI:** in `reports/2026-12-17-f0c4224.md` (code head `f0c4224`, Windows and Linux, every job).
- **Toolchain:** .NET 10 SDK, all projects `net10.0` (10.0.116 locally via apt; CI `10.0.x`). The engine binary is
  net10.0 (from 0.3.34), no packages. CI artifact downloads are blocked from
  the build workspace.

## Open items
- **O-14** (playtest 2026-12-10) The saved human game is the record line only (summary), not the decisions, so a
  played game cannot be replayed afterwards to check a complaint. Saving the decision list (or the log) would.
- **O-21** (0.1.11) A search that finds nothing gets no log line ("The search found no matching card.", ruling §2.11):
  `GameLog` compares views after each engine step and can't tell a search's shuffle from any other shuffle. Needs a
  search event on the surface (O-12a) or a cheaper signal.
- **O-1** Baselines for the bot v1 ruling (0.1.12, engine 0.3.40, agents 1.2.0, decks 87975a7, 100 games per run, seed
  0; 0.1.11 in brackets): random-1 ×4 wins 96% at 60 per player [96%] (median 35 [35], p95 51 [51]), 89% past 25 turns
  [89%]. random-2 ×4: 99% won [99%], median 19 [19], p95 36 [39], 21% past 25 [20%]. random-2 vs three random-1,
  random-2 rotated through every seat: seat 0 91% [88%], seat 1 87% [87%], seat 2 90% [90%], seat 3 85% [85%];
  **all seats 88.25% [87.5%]**. Compare bot v1 with the all-seat number only.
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
- **O-10** Bot v1 build waits on engine ask 3 (combat preview, planned as PlayerApi 1.5.0; not in 1.2.0-1.4.0) plus 3b (legal blockers per attacker; previews of other
  seats' attacks). New asks from the walkthrough: 4 confirmed (no "enters tapped" fact), 5 (no description of what an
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
- **O-11** Pinned decks are 85-90 lands in 99 (stand-ins). Mulligan dial `keep7MaxLands` 6 until the decks change.

## 2026-12-17, from 5efc6ed (main): O-10, O-24, closed in 0.2.1 (e4758de), text as it stood

- **O-10** Bot v1 step 2b (attacks, blocks, tests 10-15, 1,000 games) waits on engine ask 3 (combat preview, planned
  as PlayerApi 1.5.0) plus 3b (legal blockers per attacker; previews of other seats' attacks). New asks from the walkthrough: 4 confirmed (no "enters tapped" fact), 5 (no description of what an
  activated ability does; bushido absent from `Keywords`). See `docs/BOT_V1.md` §8.
- **O-24** (0.2.0) bot-v1 as Frodo won 0 of 12 in a smoke run: the tall style equips the commander, which the combat
  stand-in keeps home. Check again in step 2b.

## Block "2026-12-25, O-28 closed (play 0.6.0)"

- **O-28** (0.5.0) **Engine fault:** with Norn's Annex and many attackers, `RequestAttackCost` lists every way to pay
  (`ManaCost.Resolutions`, 2^attackers) and runs out of memory. CLI seed 7389 (bot-v1 + 3 random-2, rotated, 60 per
  seat) reproduces it; so do 7349 and 7433. Listed as a known fault in the app. After the engine fix: re-pin, rerun the finish line on
  fresh seeds, remove the notes (`app.js`, `verify-windows.yml`).

## 2026-12-25, from 97b5114

- **O-28** closed in 0.6.0 (engine 0.3.66: the attack-cost memory fault; text in the archive).
- **O-19** Screenshots work in the build workspace now (Chromium and Playwright are preinstalled).
- **O-3** Ward guard and menace retry are unit-tested only; no card in the pinned decks has ward or menace.

## 2026-12-27 trim: HANDOFF as of 0.10.0


# HANDOFF (State)

Replaced each slice. Read second, after `CLAUDE.md`. Older text: `docs/archive/handoff-archive.md` (history; read a block only when a line here points at it).

## State 
- **Version:** play 0.10.0 (milestone 3's last slice).
- **Current ruling:** `rulings/play/PLAY-2026-12-26-finish-303.md`.
- **Windows build:** artifact `mtg-play-<version>-windows`, uploaded only when all three `verify-windows` jobs pass
  (`.claude/skills/verify`); the app's heap stops at 4 GB.
- **Engine pin:** 0.3.83 (`engine/0.3.83/PLAYER_API.md`).
  **Decks pin:** compiler `af253b9`, 303 of 305 deck lines (Cathedral of Serra, Mountain Stronghold are basic lands).
  `tests/fixtures/decks-0.6.0/` feeds one test.
- **Agents:** random-1 and random-2 1.7.0, human (version = play version), **bot-v1 1.7.0** with `default@1.7.0`
  (`docs/BOT_V1.md` §19); the page plays against bot-v1.
- **Seeds:** practice 2000-2999 (free); 14000-14999 judged on 0.10.0's PR (also the CI default: name a fresh range
  next time); 13000-13999, 12000-12999, 11000-11999, 10000-10999, 9000-9999, 8000-8999, 7000-7999, 6000-6999,
  5000-5999 and 0-999 used. CI runs the finish line only on `workflow_dispatch` or a PR's `opened`.
- **User decision (2026-12-05):** bot v1 mulligan keeps 7 with 2-6 lands and a spell while the decks are stand-in heavy.
- **Record schema:** play-record/2, summary play-summary/4, join play-join/1 (`docs/RECORD.md`); goldens in `tests/golden/`.
- **Last evidence:** the 0.10.0 report in `reports/`.
- Interface, way of working, caps, workflows and toolchain notes: archive block "2026-12-17, from 5860fb9".

## Open items 
- **O-14** (playtest 2026-12-10) The saved record line holds no decisions. A bug report (0.4.0) does (the human's
  answers, which replay the game); a game without a report still can't be replayed.
- **O-21** (0.8.0) An answered search that finds nothing is logged. A search with no card to take, or another player's, is
  not: the engine gives no search event (O-12a, engine ask).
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
  pays; pressing it still starts the cast. In Known problems (no pinned deck card shows it).
- **O-23** (0.2.0) Engine, seed 10 of the bot run: with all lands tapped, Tarrian's Soulcleaver's equip was offered as
  payable again and again, and Dáin (the commander, untapped) was never among its targets. bot-v1 equips each
  Equipment once a turn now; the engine side is for the user to relay.
- **O-25** (0.2.1) Decks cfe9a2f add Path of Mettle // Metzali's back-face abilities; with no description of what an
  activated ability does (O-10's ask 5, `docs/BOT_V1.md` §8), profile `default@1.0.1` sets both to never. Vrondiss's
  low win rate was combat, not roles (`docs/BOT_V1.md` §12, bot v1.1): still the weakest seat (58.8% on practice).
- **O-26** (0.2.1) BOT_V1 asks still open from O-10 (closed): 3b's other-seat attack previews are not used; ask 4 (no
  "enters tapped" fact) and ask 5 (no ability description; bushido absent from `Keywords`).
- **O-27** Reload after New game fixed (0.8.0). PR 19 review F3 (slow menu test) and F5 (engine-error path) still carried.
- **O-29** 7349 and 7433 ran past 1 hour on 0.3.66; not re-run.
- **O-31** Fixed (0.10.0): the Klauth's Will stall (seed 13079 ends).
- **O-32** Fixed (0.10.0): a discarded tab keeps the game; `versions.mjs` really discards one.
- **O-33** (0.10.0) bot-v1 can think long on a very large board (worst 58 s rigged, 16 s real decks). In Known problems.
- **O-3, O-19, O-28:** settled or unchanged; text in the archive block "2026-12-25, from 97b5114".
- **O-30** (0.7.0) Fixed: CI ends within 40 minutes (`ci.yml` parts; a new test lands in `rest` unless `PartOf`
  names it). Call `SeatFacts`, not `PlayerSeat.CardFacts`: the engine builds the whole view per call (engine ask).
- **O-11** Decks cfe9a2f play 68-78 lands of 99 (stand-ins included; 87975a7: 85-90). Mulligan dial `keep7MaxLands` 6
  stays until the user rules on it.

## Next 
- Fix what the user finds in the test build (bug-report files).
- Milestone 3's two banding lands are the only deck lines left.
- Engine asks: search events (O-21); graveyard order (CR 404.3).
- Untried by any machine: SmartScreen, unzip by Explorer, a PC without Edge, the look on the user's screen.
