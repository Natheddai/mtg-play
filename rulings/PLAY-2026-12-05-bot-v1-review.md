# Play review — bot v1 step 1, the walkthrough (mtg-play PR 1, head `623c4e4`)

Date: 2026-12-05 · Reviewer. Roadmap: **milestone 2** (bot v1 + headless runner). Commit verbatim with bot v1 step 2, before its ruling (`PLAY-2026-12-05-bot-v1-step2.md`).

**In plain terms:** the plan for the first computer player that tries to win is approved, with five small corrections that step 2 makes while building. The plan follows every rule the user set; the one real design choice (a hand-written table saying what each card in the four decks is for, because the engine doesn't say) is accepted as a stopgap, with the engine asked to describe abilities so the table can go later. Two rule numbers in the plan were wrong and are corrected below. Nothing is needed from the user beyond merging.

## Verdict: approved with changes (T2: an agent's decision rules)
Checked: the three first commits are byte-identical to `rulings/play/` (slice 3 review, bot v1 ruling, `CLAUDE.start.md` → `CLAUDE.md`); the PR touches only docs, `HANDOFF.md`, the report and `rulings/`; all 21 request kinds of `PLAYER_API.md` §7 have a row; tie orders are fixed and no randomness is read (P3); the record needs no new key (`profile` = `default@1.0.0`, hash pinned by a test); the user's mulligan decision of 2026-12-05 (2–6 lands at 7) is in the profile as `keep7MaxLands: 6`. CI on the head: see the PR comment (the verdict stands only with every job green on both systems).

## The card-role table (the design choice to rule on): accepted, as a declared special case
- **Why it passes:** it is strategy data, not rules. The engine still lists what is legal and decides what happens; the table only says which offered option the bot likes (a mana rock is "ramp", a fetch land "fetchLand", an unknown activation "never"). The surface gives no description of activated abilities (Verified by the builder; reviewer agrees from `PLAYER_API.md` §9: `Text` is not promised), so the bot has no other honest source. Reading card text instead would be fragile and a step towards rules logic in Play.
- **Generality check (START §9):** it is a special case shaped by four decks, so it is recorded here with its general form named: engine **ask 5** (`notes/engine-asks-player-surface-1.1.md`: a structured description of each activated ability's effect, generated from the DSL vocabulary). Once that ships, the table shrinks to strategy only, with a test showing no behaviour change.
- **Conditions (step 2):** (a) a coverage check over the finish-line run: every `ActivateAbility` the engine offers bot v1 has a role key or is an Equipment's equip, and the run counts every target request for a card whose role is the default `spell`; both must be zero misses on the pinned decks, and any miss is a report line, not a guess. (b) The table stays in `profiles/default.json` while there is one profile; when a second profile is ruled, split the card knowledge into its own versioned file (and name it in the record then).
- "You may" answers keyed by the stack item's definition id and the pinned sentence (§3e): accepted, with its test. Vrondiss's dice "you may" (deal 1 damage to itself) can't be pinned until a dice card is supported; it falls to the default yes, which matches the user's notes §1 ("e.g. Vrondiss dealing 1 damage to himself when he survives it") except for the survival check. Open item for the combo profile, not a step-2 blocker.
- Single blocks only, no gang blocks (§5): accepted as a declared simplification for v1.

## Corrections (made in `docs/BOT_V1.md` in step 2)
1. **Menace is CR 702.111b, not 702.110b** (702.110b is exploit; checked in the engine's vendored `MagicCompRules_20261106.txt`).
2. **Conditional "enters tapped" is a replacement effect, CR 614.1c–d**, not 305.7 (305.7 is about setting a land's basic land types). The conclusion stands: bot v1 doesn't judge check lands; the engine answers that (ask 4).
3. **Lethal is the preview's answer, not the bot's.** §5 blocking step 1 counts "life, or 21 commander damage (903.10a)" itself; that is a rules judgment. The preview reports who would lose (ask 3b, third bullet), and the bot reads it.
4. **Mulligan counts are taken on the hand as kept.** After a mulligan the bot sees 7 cards and bottoms some (CR 103.5, 103.5c: the first one free in multiplayer); its 6-card rule (2–5 lands) applies to the hand after its own bottoming rule, so state that, with a test.
5. **Games per second** with previews: the report gives preview calls per game (mean and max) beside games/sec, so a slow preview shows up as itself.

CR numbers the plan cites that were checked and are right: 103.5c, 305.2, 601.2c, 605.1a, 702.6a (equip, sorcery speed), 702.21a (ward), 702.45a (bushido), 702.9b/702.17b, 903.8 (tax), 903.9a/b, 903.10a, 704.6c.

## Engine asks (folded into `notes/engine-asks-player-surface-1.1.md`)
- **3b** into ask 3: legal blockers per attacker; a preview of a combat another seat would make; who would lose.
- **4** confirmed: `CardFactsView.EntersTapped` for unconditional "enters tapped" only.
- **5** new: a structured effect description for each activated ability, and every keyword with its number (bushido N, CR 702.45a). Not on milestone 2's critical path.
