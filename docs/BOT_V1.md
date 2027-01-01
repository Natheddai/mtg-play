# Bot v1: the written walkthrough (step 1)

Ruling: `rulings/PLAY-2026-12-05-bot-v1.md`. Sources: the user's decisions (`notes/bot-v1-decisions.md` in
`Natheddai/mtg-reviewer`), the engine's player surface 1.0.0 (`engine/0.3.32/PLAYER_API.md`), the asks for 1.1
(`notes/engine-asks-player-surface-1.1.md`). **No code in this step.** Claims are marked **Verified** (checked by running
or reading the file named) or **Suspected** (reasoned, not checked). "Measured" means a throwaway probe, not committed:
random-2 in all four seats, seeds 0-39 (40 games), counting every request and every offered action.

## 0. In plain terms
Bot v1 is a computer player that tries to win. It keeps a sensible hand, plays a land every turn, taps its lands through
the engine's own mana plan for the biggest thing it can afford, casts its commander early, puts equipment on its best
creature before combat, attacks the player who is ahead when the attack is safe, and keeps enough blockers home. It
picks only from the moves the engine offers its seat, sees only its own seat, and never uses randomness: the same game
inputs always give the same game.

Three things the user should know before reading on:
1. **Today's decks are mostly lands (Verified).** Every card the compiler can't build yet is stood in by a basic land, so
   each pinned deck has 85-90 lands out of 99 (dain 90, frodo 85, slow_samurai 87, vrondiss 88). The user's mulligan rule
   ("keep 7 with 2-5 lands") would keep only 12-26% of opening hands. **The user decided (2026-12-05):** keep 7 with 2-6
   lands and at least one spell for now, and revisit when the decks have more nonland cards.
2. **No supported card in the four decks is targeted removal (Verified).** The removal rules are written and tested on
   built scenarios, but in real games today they almost never fire. The one "removal" card is Glóin's Adventure, Easy
   Pickings (1 damage to each creature your opponents control).
3. **Combat waits on the engine (ruled).** Every attack and block is judged by the engine's combat preview. The build
   (step 2) waits for it. A few extra things the preview must answer are listed in §8.

## 1. How bot v1 decides: score the offered options, pick the highest
Every request lists its legal answers. Bot v1 gives each a score from the profile's dials (§3) and picks the highest.
Ties break by a fixed order (§6). It never builds an answer the request did not list, except where the request is a
set to choose from (attackers, blockers, cards to bottom), and then every element comes from the request's lists.

Its reads, and nothing else (P2): the request; `PlayerSeat.View()` (derived power, toughness, keywords, tapped,
summoning-sick, damage, attachments, life, hand, graveyards, command zones, stack); `PlayerSeat.CardFacts(id)` (printed
mana value, cost, types, subtypes, P/T, keywords); `AvailableAction.Payable`/`Affordable`/`ManaPlan`; and, once it
ships, the engine's combat preview on `PlayerSeat`. It never reads the seed, the log, `GameEngine`, or its `AgentContext.Rng`.

**Mana:** exactly as random-2 (Verified working in slice 3): when the chosen action is `Affordable` and not `Payable`, it
submits each `ManaPlan` step in order (answering a `ManaChoiceRequest` with the step's `Choice`), then the action, with
nothing in between. The plan is dropped if any other request comes or the turn or step changes. Bot v1 never taps a mana
ability on its own; mana comes only through plans.

**Card roles (the one design choice the reviewer must rule on).** The surface does not say what a card or an activated
ability *does* (Verified: `CardFacts("sol_ring").Text` is `"Sol Ring {1} — Artifact"`, with no ability; the same for
Arcane Signet, Commander's Sphere, Hedron Archive, Dwarven Provisioner, Skyship Stalker's pumps, Cultivate, Rampant
Growth). So bot v1 cannot tell a mana rock from a do-nothing artifact, or a fetch land from a mana land. The plan: the
profile carries a **role table**, by definition id (and ability index for activations), using a fixed vocabulary (§3).
It is strategy data, not rules: the engine still decides what is legal and what happens. A card or ability not in the
table gets the default role (`spell` for a cast, `unknown` for an activation: never activated). The table covers every
supported card of the four pinned decks (a test checks it, §7). The alternative is to wait for an engine ask (§8, ask
5); the table can then shrink to nothing without a behaviour change, which a test would show.

## 2. Every request kind, and bot v1's rule (`PLAYER_API.md` §7: 21 kinds, none left out)
"Seen" = times the request came in the 40 measured games (all four seats together).

| Request (seen) | Reads | Rule | Ties |
|---|---|---|---|
| `MulliganRequest` (217) | own hand ids, `MulligansTaken`; `CardFacts` types | Count lands and spells in the hand. **User, 2026-12-05:** at 7 cards keep with 2-6 lands and at least 1 spell; at 6 keep with 2-5 lands; at 5 or fewer always keep. The user's standing rule ("2-5 lands at 7") returns as `keep7MaxLands: 5` in a new profile version when decks have more nonland cards. In multiplayer the first mulligan is free (CR 103.5c), so the hand size kept is 7 − (mulligans − 1) for the bottoming. **Counts are taken on the hand as kept** (review correction 4): the bot first applies its own bottoming rule to max(0, mulligans − 1) cards (CR 103.5) and counts what is left, so after two mulligans the 6-card rule reads the 6 cards it would keep; a test pins it. | none (yes/no) |
| `BottomCardsRequest` (41) | hand ids, `CountToBottom`, `CardFacts` | Keep the land count nearest `bottomTargetLands` (3): put back lands while the hand would still have more than 3, else spells; among spells put back the highest mana value first. | mana value high first, then definition id, then object id |
| `PriorityActionRequest` (198,562) | `Available`, view | §4 (the main loop). | §6 |
| `TargetSelectionRequest` (15) | options (each with `WardCost`), the card's role | By the role of the card being cast: `removal`: the opponent's biggest threat (§5); `protect`: own best creature (equip order, §4); anything else: the first option the seat controls if there is one, else the first option. Never an option with a `WardCost` while another option has none. | option order |
| `ChooseCopyTargetsRequest` (0) | | Keep the targets (empty answer). No copy card in the decks. | |
| `ManaPaymentRequest` (1,092) | | Auto-pay (`GenericFrom` null), as random-1 and random-2. | |
| `AbilityTargetsRequest` (2,969) | `SourceObjectId`, `AbilityIndex`, `TriggerId`, options | Equip (an ability of an Equipment): the creature bot v1 chose when it activated (§4). Frodo's trigger (`TriggerId` set, options are Equipment): the Equipment not yet on Frodo with the highest mana value. Other: as `TargetSelectionRequest` by the ability's role. | mana value, then object id |
| `AbilityCostChoiceRequest` (0) | option sets of own hand ids | The set with the lowest total card score (§5, discard order). | option index |
| `AbilityManaPaymentRequest` (1) | options | The first option. | |
| `ManaChoiceRequest` (120) | options | The plan step's `Choice` while following a plan; otherwise the first option. | |
| `TriggerOrderRequest` (35) | | Presented order (always legal; ids are opaque, A-4). | |
| `ReplacementOrderRequest` (0) | | Presented order. | |
| `DiscardRequest` (372) | hand, `CardFacts`, view | Discard the lowest-scored cards (§5): excess lands first, then the lowest mana value spell. | score, then object id |
| `DeclareAttackersRequest` (2,892) | legal attackers, view, preview | §5 attacking. | §6 |
| `DeclareBlockersRequest` (1,031) | attackers, legal blockers, view, preview | §5 blocking. | §6 |
| `OrderBlockersRequest` (68) | | Presented order (slated for removal, O-2 of the engine). | |
| `SearchLibraryRequest` (86) | `Eligible`, `Min`/`Max`, `Purpose`, `CardFacts` | Take `Max` (capped at the eligible count): the most a search allows is best for every search in the decks (lands, equipment, Dwarves, a creature). Pick by §5 search order. | score, then object id |
| `ArrangeLibraryTopRequest` (10) | cards | Cheapest first on top (mana value low first), so the next draws are castable. | definition id, object id |
| `AssignFoundCardsRequest` (9) | cards, `Slots` | Cultivate: the land making the colour the hand needs most goes to the first slot (battlefield); the rest in order. | §5 search order |
| `CommanderZoneChoiceRequest` (274) | | Always yes (command zone; user's rule, CR 903.9a/b). | |
| `OptionalEffectRequest` (339) | `SourceStackId` → the stack item's `DefinitionId` | The profile's `optional` table (§3e); default for one not in it: yes. | |

Any other request type fails the game with its name (`UnknownRequestKind`, as random-1). A menace-style rejection has
no follow-up in bot v1: it never proposes a lone block on a creature with `menace` in its keywords (§5), so a rejection
is a P5 bug.

## 3. The profile: `profiles/default.json`
The dials live in a file, not in code. Integers only (P6: byte-stable). Exact shape:

```json
{
  "name": "default",
  "version": "1.0.0",
  "mulligan": { "keep7MinLands": 2, "keep7MaxLands": 6, "keep7MinSpells": 1,
                "keep6MinLands": 2, "keep6MaxLands": 5, "alwaysKeepAtOrBelow": 5, "bottomTargetLands": 3 },
  "rampTurns": 4,
  "commanderFocus": 100,
  "aggression": 0,
  "removalPatience": 3,
  "boardStyle": "tall",
  "attackTarget": "mostThreatening",
  "threatModel": "largestOpponent",
  "commanderValue": 4,
  "minLifeToFetch": 6,
  "maxPreviewsPerDecision": 128,
  "evasionKeywords": ["flying", "menace", "shadow", "horsemanship", "fear", "intimidate", "skulk"],
  "roles": {
    "sol_ring": "ramp", "arcane_signet": "ramp", "commander_s_sphere": "ramp", "hedron_archive": "ramp",
    "cultivate": "ramp", "rampant_growth": "ramp",
    "gloin_the_mighty@adventure": "sweeperOpponents", "bofur_reliable_guardian@adventure": "protect",
    "arid_mesa#0": "fetchLand", "arcane_encyclopedia#0": "draw", "dwarven_provisioner#0": "pumpTeam",
    "skyship_stalker#0": "pumpSelf", "skyship_stalker#1": "never", "skyship_stalker#2": "never",
    "hedron_archive#1": "never", "commander_s_sphere#1": "never",
    "the_autonomous_furnace#0": "never", "the_hunter_maze#0": "never", "mossfire_valley#0": "never",
    "the_autonomous_furnace": "tapLand", "the_hunter_maze": "tapLand"
  },
  "optional": [
    { "source": "frodo_determined_hero", "answer": true },
    { "source": "vrondiss_rage_of_ancients", "answer": true }
  ],
  "optionalDefault": true
}
```

**a. The dials and what each changes**
| Dial | Default | Changes |
|---|---|---|
| `mulligan.*` | above | §2 mulligan and bottoming. `keep7MaxLands` is 6 by the user's choice of 2026-12-05 (5 once decks have more nonland cards). |
| `rampTurns` | 4 | On turns 1-`rampTurns` (the seat's own turn count) a `ramp` card outscores every other cast. |
| `commanderFocus` | 100 | Score bonus for casting the commander (beats any mana value). 0 = treat it as any spell. |
| `aggression` | 0 | How much an attack must gain: a creature attacks when its worst outcome over the defender's legal single blocks is a gain ≥ −`aggression` (gain = value of what dies on their side − value of what dies on ours, §5). 0 = never into a losing trade; higher = attacks into worse trades. |
| `removalPatience` | 3 | Removal is cast only at a target worth at least this (value, §5). Higher = saves removal for bigger threats. |
| `commanderValue` | 4 | Added to a commander's value (theirs and ours): attacks and blocks guard it, removal prefers it. |
| `boardStyle` | `tall` | `tall`: all equipment onto the best creature. `wide`: each equip goes to the best creature with no equipment yet. |
| `attackTarget` | `mostThreatening` | Whom to attack: the opponent with the most total power on board (commander included), then highest life, then next seat in turn order. Other values (`lowestLife`, `nextSeat`) are for later profiles. |
| `threatModel` | `largestOpponent` | Keeping blockers home: assume the one opponent with the most power attacks with everything next turn. (`allOpponents` is the paranoid variant.) |
| `maxPreviewsPerDecision` | 128 | Bound on combat-preview calls for one attack or block decision (§5). |
| `minLifeToFetch` | 6 | A fetch land (pays 1 life) is used only at or above this life. |
| `evasionKeywords` | list | What counts as "evasive" when choosing the creature to equip. |
| `roles` | table | §1. Vocabulary: `ramp`, `spell` (default), `removal`, `sweeperOpponents`, `protect`, `boost`, `removalTapped` (§17), `tapLand`, and for activations `fetchLand`, `draw`, `pumpSelf`, `pumpTeam`, `never` (`unknown` default = never). Keys: `<definition id>` for a card, `<id>@adventure` for its Adventure, `<id>#<ability index>` for an `ActivateAbility` (index as the engine offers it). |
| `optional` | table | §3e. |

**b. Card value** (used by attacks, blocks, removal, discard): a creature on the battlefield is worth its printed mana value
(`CardFacts.ManaValue`) + the mana value of each permanent attached to it + `commanderValue` if it is a commander;
a token is worth its derived power. A card in hand is worth its mana value; a land in hand is worth 0 when the seat has
at least 6 lands between battlefield and hand, else 10. (Integers; no rounding anywhere.)

**c. Versioning.** Changing any byte of a shipped profile requires a new `version`. A test pins each shipped profile's
SHA-256 to its `name@version` (§7), so an edit without a bump fails CI.

**d. Why roles rather than text.** `CardFacts.Text` is not promised word for word (`PLAYER_API.md` §9) and omits
activated abilities (Verified above). Matching card text would be both fragile and a step towards rules logic.

**e. "You may" table.** The request carries only `SourceStackId`, `EffectIndex` and a sentence. Bot v1 looks up the
stack item (view) for its `DefinitionId` and matches `(source, description)` with `*` standing for the rule number in
brackets. The description text is not promised (`PLAYER_API.md` §9), so a test (§7) pins the three sentences on the
pinned engine: if a re-pin changes one, the test fails and the table is updated with a profile version bump. Unmatched
→ `optionalDefault` (yes).

## 4. The priority loop (`PriorityActionRequest`)
Bot v1 acts only when the request is in its own turn (`view.ActivePlayer == seat`), with one exception below. On others'
turns it passes. Inside its own turn, each request it scores every offered non-`Pass` action and takes the best one with
a score above 0; with none, it passes. Each accepted action brings a fresh request, so the loop repeats until nothing
scores. Scores (integers; higher first):

| Step | Action | Score |
|---|---|---|
| Main 1 or 2 | `PlayLand` | 10,000 (always first: one per turn, CR 305.2). Which land: §4a. |
| Main 1 | `ActivateAbility` with role `fetchLand` and life ≥ `minLifeToFetch` | 9,000 (ramp; only once a land drop is made or no land is offered). |
| Main 1 or 2 | cast with role `ramp`, own turn count ≤ `rampTurns`, `Affordable` | 5,000 + mana value |
| Main 1 or 2 | cast of the own commander from the command zone, `Affordable` | 1,000 + `commanderFocus` + mana value |
| Main 1 or 2 | any other cast with role `spell`, `ramp` (after `rampTurns`) or `tapLand`, `Affordable` | 1,000 + mana value |
| Main 1 or 2 | `CastAdventure` with role `sweeperOpponents` | 1,000 + total value of opposing creatures it would kill (toughness − damage ≤ 1, not indestructible), if that total ≥ `removalPatience`; else 0 (cast the creature side instead) |
| Main 1 or 2 | cast with role `removal` | 1,000 + the target's value, when a target worth ≥ `removalPatience` exists with no ward; else 0 |
| Main 1 or 2 | `CastAdventure` with role `protect` | 0 (never in bot v1: protection needs reading the stack in response) |
| Main 1 only | `ActivateAbility` on an Equipment (equip) | 500 + value of the best creature it would move to, when that creature is not already carrying it (§4b) |
| Main 2 only | `ActivateAbility` with role `draw` | 100 (spare mana after every cast) |
| Declare blockers, own attack | `ActivateAbility` with role `pumpSelf` on an attacking creature no one blocks | 50 (more damage, no combat question) |
| Declare blockers, own attack | role `pumpTeam` with two or more unblocked attackers | 50 |
| any | `ActivateManaAbility`, or an `ActivateAbility` with role `unknown`/`never` | 0 (mana only through plans) |

Commander: cast as soon as the engine offers it `Affordable` (the offer already includes the tax, CR 903.8); the
`CommanderZoneChoiceRequest` always answers yes (903.9a/b), so it is recast when the tax can be paid.
**Exception on others' turns:** if an opponent's attack would kill bot v1 (preview, §5) and it holds an instant with
role `removal` that is `Affordable` in the declare-blockers step, it casts it at the attacker that deals it the most
damage. No such card is in the decks today.

**a. Which land.** Lands with role `tapLand` (enter tapped always) are played when the bot does not need the mana this
turn: no nonland card in hand with mana value ≤ (untapped lands + untapped `ramp` permanents + 1) is unaffordable now.
Otherwise a land without that role. Ties: definition id ordinal, then object id. **Gap (ask 4, Verified):** the surface
has no "enters tapped" fact. `CardFacts.Text` does say it for Clifftop Retreat, Cinder Glade, Radiant Summit, The
Autonomous Furnace and The Hunter Maze, but the text is not promised; the conditional ones (Cinder Glade, Radiant Summit,
Clifftop Retreat) are left out of `tapLand` because whether they enter tapped is a rules question (a replacement
effect, CR 614.1c–d; review correction 2) bot v1 must not answer.

**b. Equip.** The best creature: the own commander if on the battlefield; else the best evasive one (keyword in
`evasionKeywords`; highest value); else the highest derived power; ties by object id. `boardStyle: wide` picks the best
creature carrying no equipment. Only in main phase 1 (CR 702.6a: sorcery speed; before combat). Equip costs come
from the engine's `Affordable`/`ManaPlan`, Dwarven Mauler's reduction included.

## 5. Combat, removal, search and discard
**Combat is judged only by the engine's preview** (ruled, §3 of the ruling). Bot v1 computes no damage, no first strike,
no bushido, no prevention. Written against the shape in the asks note: `PreviewCombat(attacks, blocks) → CombatPreview`
with, per creature, damage dealt and taken and whether it dies, and per player the damage taken. **Depends on the
preview, marked (P):** the extra answers in §8 ask 3b.

**Attacking (`DeclareAttackersRequest`).**
1. Choose the defender by `attackTarget` among opponents still in the game that appear in some
   `CanAttackPlayerIndices`.
2. For each legal attacker, in request order: the defender's possible single blocks come from the preview (P: the
   defender's creatures that could legally block it). For each possible blocker b, preview {this attacker → defender,
   b blocks it}; also preview "no block". Gain = value of what dies on their side − value of what dies on ours, plus,
   for "no block", 1 per point of damage to the defender. The creature is a candidate when the worst gain ≥
   −`aggression`. The commander also needs "survives every single block" (never lose the commander to a block).
3. **Keep blockers home:** take the opponent named by `threatModel`; preview their whole board attacking bot v1 with
   bot v1's untapped, non-attacking creatures each blocking the attacker the preview says it can block with the most
   power (P: blocks by other seats' creatures). Remove candidates (lowest value first) from the attack until that
   preview leaves bot v1 alive. Vigilance creatures stay home anyway (keywords, derived).
4. Declare the remaining candidates at the chosen defender. If one cannot attack that player, it attacks the next
   opponent in the same order.
Speed (review correction 5): each run report gives preview calls per game (mean and max) beside games per second, so
a slow preview shows as itself. Previews: at most (attackers × (blockers + 1)) + (attackers + 1), capped by `maxPreviewsPerDecision`; past the cap the
remaining attackers stay home (request order). Gang blocks are not considered (one combat, single blocks: declared
simplification).

**Blocking (`DeclareBlockersRequest`).**
1. Preview with no blocks. If the preview says bot v1 would lose (the preview reports who would lose; bot v1 counts no
   life or commander damage itself: review correction 3), chump-block: the attacker that deals the most damage gets the lowest-value legal blocker, repeat until the preview
   says bot v1 survives or no blocker is left.
2. Value blocks: for each pair (attacker at bot v1, unused legal blocker), preview the single block. Take the best pair
   (blocker kills it and survives first, then trades where the attacker's value > the blocker's), repeat. The commander
   blocks only when the preview says it survives. Never a lone block on an attacker with `menace` (CR 702.111b; review correction 1; bot v1
   never double-blocks).
3. Ties: higher gain, then attacker object id, then blocker object id. Previews capped as above.

**Removal and damage** (role `removal`): the target is the opponent's biggest threat: highest value, the commander first
on a tie, then highest derived power, then object id; finishing a creature it can kill (damage ≥ toughness − damage
marked) beats a bigger one it can't. Never its own permanents (the Vrondiss self-damage line is the combo profile's).
Never a permanent with `WardCost` (no ward in the decks; the pool test the ruling allows needs the target count, ask 2,
so bot v1 takes the safe side).

**Targeted or not (O-9).** Until the engine gives a target count, bot v1 knows a cast is targeted only from its role
(`removal`, `protect`) or, for an activation, from the ability being equip. A role-`spell` cast that turns out to ask for
a target (a card the table doesn't know) takes the rule in §2 and is a gap in the report, not a guess at text.

**Search order:** lands first if the search's eligible cards are lands: the land whose basic land types make the colour
the hand's spells need most and the battlefield makes least (colour pips of hand spells minus own untapped sources of
that colour), then the highest-value card. For a non-land search, the highest-value card (equipment: highest mana value).
**Discard order:** lowest card value first (§3b), so extra lands go first.

## 6. Determinism (P3)
No randomness. Bot v1 never reads `AgentContext.Rng` and never the seed (A-2). Every tie breaks by a documented order:
for spells mana value high first, then definition id (ordinal), then object id; for permanents value, then object id; for
targets and options the request's order. Name `bot-v1`, version `1.0.0`. Its own state is only the mana plan being
followed (as random-2), which depends only on its requests and views. Same inputs, same records on Windows and Linux.

## 7. The record
`play-record/2` already has `profile` per seat (Verified, `docs/RECORD.md`). Bot v1 writes `"profile":
"default@1.0.0"`, `agent: "bot-v1"`, `agentVersion: "1.0.0"`. **No new key, so no `play-record/3`.** `docs/RECORD.md`
gains one line: `profile` is `<name>@<version>` of the profile file, `null` for agents without one. The runner gets
`--profile <file>` (default `profiles/default.json`); the record names the profile, the file's hash is pinned by the test.

## 8. What the engine doesn't give yet (gaps), and what bot v1 does instead
| Gap | Bot v1 meanwhile | Ask |
|---|---|---|
| Which abilities are mana abilities (O-8) | Never taps mana except through `ManaPlan`; non-mana activations only by role table. | ask 1 |
| How many targets a cast needs (O-9) | Targeted-ness from the role table; never targets ward. | ask 2 |
| Combat outcome | **Build waits** (ruled). | ask 3 |
| **3b (new):** for an attack, which of the defender's creatures could legally block each attacker; and a preview of a combat another seat would make (for "keep blockers home") | Needed by §5 steps 2-3. Without 3b, step 2 would treat every untapped creature of the defender as a possible blocker (flying/reach are rules), which the ruling forbids. | add to ask 3 |
| "Enters tapped" (Verified: no structured fact) | Role `tapLand` for the two unconditional ones; others in fixed order. | ask 4, now confirmed |
| **5 (new):** what an activated ability does (Verified: `CardFacts.Text` lists no activated ability for Sol Ring, Arcane Signet, Commander's Sphere, Hedron Archive, Dwarven Provisioner, Skyship Stalker, Arcane Encyclopedia), and that bushido shows in no `Keywords` list (Verified: Konda, Devoted Retainer etc. show `[]` or only vigilance/first strike/flying; the text renders it as a trigger) | Role table in the profile. Bushido is seen only through the preview. | new: a per-ability sentence or role on `AvailableAction`/`CardFacts` |

**§1e count: every "you may" and every activated ability in the four decks' supported cards** (from the deck files and
the 40 measured games; Verified unless marked):
- "You may" (`OptionalEffectRequest`): Frodo's attach trigger on entering (14 seen) and on attacking (204 seen): **yes**.
  Vrondiss's Dragon Spirit token when dealt damage (121 seen): **yes**. Vrondiss's "deal 1 damage to itself" when you
  roll dice: never asked (no supported card rolls dice): **default yes would be wrong**, so the table should list it
  as **no** once its sentence is known; it cannot be pinned until it fires (Suspected gap, report).
  Cultivate's "up to two" is a search `Max`, not a "you may".
- Activated abilities, as offered (`definition#index`), and bot v1's answer:
  - Mana (only via `ManaPlan`): Sol Ring #0, Arcane Signet #0, Command Tower #0, Clifftop Retreat #0, Commander's
    Sphere #0, Hedron Archive #0; `ActivateManaAbility` on basics, Plateau, Radiant Summit, Cinder Glade, The Autonomous
    Furnace, The Hunter Maze.
  - Equip (§4b): Basilisk Collar, Darksteel Plate, Fireshrieker, Kor Halberd, Loxodon Warhammer, Swiftfoot Boots,
    Sword of Vengeance, Vulshok Morningstar.
  - Arid Mesa #0 (fetch): main 1, life ≥ 6. Arcane Encyclopedia #0 (draw): main 2 with spare mana. Dwarven Provisioner
    #0 (team +1/+1) and Skyship Stalker #0 (+1/+0): after blocks, for unblocked attackers.
  - **Never in bot v1:** Skyship Stalker #1 (first strike) and #2 (haste), Hedron Archive #1, Commander's Sphere #1,
    The Autonomous Furnace and The Hunter Maze sacrifice-draw (offered as `ActivateAbility` #0: Suspected that #0 is
    the sacrifice ability, since the mana one comes as `ActivateManaAbility` #0), Mossfire Valley #0 (a mana ability that
    is never in a plan).

## 9. The tests step 2 will add (each a Magic scenario)
Decision tests build a `PlayerView` and requests by hand and call bot v1's pure decision core (it takes the view, the
facts and a preview function, so no engine state is faked); every one has a matching in-game check over seeded games
that also replays from the log (P4).
1. **Mulligan:** a 7-card hand of 7 Plains is sent back; 4 Plains + Swiftfoot Boots + Kor Halberd + Open the Armory
   (any 7 with 2-6 lands and a spell) is kept; at 5 cards anything is kept.
2. **Bottom:** after a mulligan with 5 Plains and 2 spells, two Plains go to the bottom.
3. **Land first:** Frodo's player in main 1 with a Plains in hand and an affordable Kor Halberd plays the Plains before
   casting.
4. **Tapped land when idle:** Vrondiss's player holding The Hunter Maze and a Forest, with nothing castable for one more
   mana, plays the Hunter Maze.
5. **Ramp first:** on its turn 2, Konda's player with Sol Ring and Devoted Retainer affordable casts Sol Ring.
6. **Biggest spell:** after turn 4, with Samurai Enforcers (6) and Kitsune Blademaster (3) both affordable, it casts
   Enforcers.
7. **Commander:** Dáin is affordable from the command zone together with Twinscroll Shaman: it casts Dáin. After Dáin
   dies it puts him in the command zone and recasts him when it can pay 7.
8. **Equip before combat:** Frodo's player has Swiftfoot Boots and two untapped Plains in main phase 1: it equips the
   Boots to Frodo before combat. With Frodo absent and Mothrider Samurai (flying) and a 4-power ground creature, it
   equips the Mothrider.
9. **Frodo's trigger:** Frodo attacks with Vulshok Morningstar and Kor Halberd unattached: it says yes and attaches the
   Morningstar.
10. **Attack the leader:** opponents with 3, 9 and 5 total power: it attacks the one with 9 (life breaks a tie).
11. **Safe attack:** a 4/5 attacks into a board of 2/2s; a 2/2 does not attack into a 4/4 (preview stub says it dies
    for nothing); a Konda-style blocker the preview says grows to 8/8 stops the attack.
12. **Keep blockers home:** at 6 life facing an opponent with 7 power, it keeps back enough untapped creatures that
    the preview says it survives.
13. **Chump only to survive:** facing lethal, it blocks the biggest attacker with its smallest creature; facing
    non-lethal damage with no good block, it doesn't block.
14. **Good blocks:** its 3/3 blocks an attacking 2/2 (kills it and survives); its commander does not block when the
    preview says it would die.
15. **No lone block on menace.**
16. **Removal at the threat:** with a removal card, it targets the opposing commander over an equal-power creature, and
    never a ward permanent.
17. **Easy Pickings:** it casts the Adventure when it kills opposing 1-toughness creatures worth ≥ 3, else casts Glóin.
18. **Vrondiss token:** dealt damage, it says yes to the Dragon Spirit.
19. **Search:** Cultivate with Forests and Mountains in the library and a red spell in hand puts a Mountain onto the
    battlefield.
20. **Discard:** with 9 cards including 6 Plains, it discards a Plains.
21. **Determinism:** two runs of the same seeds give byte-identical records; bot v1 draws nothing from its stream.
22. **Profile pinned:** `profiles/default.json`'s SHA-256 equals the hash pinned for `default@1.0.0`; every role key
    names a definition in the pinned decks; the three "you may" sentences match the pinned engine.
23. **Every request kind answered:** across the four-deck games, every kind in §2 that occurs gets an answer and bot v1
    has `rejections == 0` (P5).

## 10. Step 2a as built (play 0.2.0, `bot-v1` 0.9.0)
Ruling `PLAY-2026-12-17-bot-v1-step2a.md`: everything above except attacking and blocking. What the build adds or settles:
- **Combat stand-in** (until step 2b): every offered attacker but the own commander attacks the §5 defender (most power,
  then life, then turn order), or the attacker's first legal player; no blocks. Game summaries say so. Tests 10–15
  print PENDING.
- **Requests §2 left open:** `EntryChoiceRequest` takes the first option; `ManaSourcesRequest` takes the engine's
  suggestion; a refused target is retried on the other options, no-ward first, then the request is cancelled where it
  is cancelable (`FollowUp`).
- **Own turns** for `rampTurns` count the turns bot v1 has been the active player, not the game's turn number.
- **Mana abilities** the engine offers as `ActivateAbility` (Sol Ring, Arcane Signet, Hedron Archive, Treasure tokens
  `<card>::token::0#0`, …) are keyed `never`: mana comes only through `ManaPlan` (gap O-8).
- **Trigger targets:** key `<id>#trigger` (protect or removal). A trigger whose source has left the battlefield (a
  "dies" trigger) is matched by the definition bot v1 saw for that object earlier.
- **Granted abilities:** an ability an Equipment gives its carrier is offered as the carrier's own (`frodo_determined_hero#0`
  is Wrench's tap ability); key `<equipment>#granted` (Wrench: `never`).
- **Removal with no creature to hit** targets an opponent (most power, then life, then turn order), then an opposing
  permanent; never itself or its own.
- **Adventure halves (test 17):** when the Adventure would sweep enough, the creature side scores 0 that turn, to be
  cast from exile later (CR 715.4).
- **"You may" rows:** Frodo (ETB, attacks), Vrondiss (dealt damage), Indebted Samurai (dies, watcher): all yes.

## 11. Step 2b as built (play 0.2.1, `bot-v1` 1.0.0, profile `default@1.0.1`)
Ruling `PLAY-2026-12-17-bot-v1-step2b.md`, engine 0.3.41 (`PlayerApi` 1.5.0, §4c). The stand-in is gone; §5 runs through
`PlayerSeat.PreviewCombat` and `PreviewBlocks` (`src/MtgPlay/BotV1Combat.cs`). Bot v1 counts no damage or life itself.
- **Unknown previews:** not legal, not `Complete`, or flagged `Unexpected` or `Budget`. Attacking, the creature stays
  home; blocking, bot v1 blocks as if it would lose (chump step). A single block the engine calls illegal (and
  `Complete`) is skipped as a block the defender can't make. `HiddenZoneTouched`, `LeftOutHidden`, `TurnsAdvanced` and
  `NoOtherActions` are counted, not feared.
- **Single blocks only** (§5's simplification): an attacker the engine says needs 2 or more blockers (`MinimumBlockers`)
  meets no single block when attacking, and gets no block when blocking (menace, 702.111b; the engine enforces it).
- **Budget:** `maxPreviewsPerDecision` 128 per decision; attacking keeps one preview per attacker plus one for the
  keep-home check. Past the cap: remaining attackers stay home; keep-home keeps every candidate home; block search stops.
- **Defender:** per attacker, the first opponent in the §5 order (most power, then life, then turn order) that it can
  attack. **Keep home:** the threat is the first opponent in that order; all its creatures (no `defender`) attack bot v1.
- **Mana abilities** (O-8 closed): `AvailableAction.IsManaAbility` is never a choice and needs no role (score 0, not
  counted for role coverage); the page's auto-pass reads the same flag instead of the sentence. `TargetsRequired`: a
  removal activation with no targets skips the ward guard.
- **Profile 1.0.1:** Metzali, Tower of Triumph (`path_of_mettle::back#1`, `#2`, new in decks cfe9a2f) keyed `never`.
- **Trace:** `BotV1Core.LastCombat` records each combat decision (worst gain per attacker, kept home, lethal, chumps,
  value blocks, minimum blockers, previews); tests and the in-game checks read it.
- **Runs:** `--rotate-agents` turns the agent list by game seed (seat s gets agent `(s − seed mod n) mod n`), so seed
  ranges join into one run; `join` puts shard records back in seed order (`docs/RECORD.md`).

## 12. v1.1: the Vrondiss seat
Ruling `PLAY-2026-12-17-bot-v1-vrondiss.md`. Diagnosis written before any code change, from the practice seeds only
(2000–2999, the finish-line setup; bot v1 1.0.0 won 707/1,000, as Vrondiss 125/250 = 50.0%). Each of the 250 Vrondiss
games (seeds ≡ 3 mod 4) was replayed with a combat trace (worst gain per attacker, keep-home result, declared attackers);
the replays won the same 125 games.

**What loses.** 125 losses: 109 to life 0 (704.5a), 16 to commander damage (704.6c). In losses Vrondiss attacks
2.3 times a game (5.2 in wins). Two rules hold attackers back:
1. **Keep-home when staying home doesn't save it.** The keep-home check drops the lowest-value candidate while the
   threat's full attack would still kill bot v1, and keeps going until no candidate is left, even when the last check
   says bot v1 dies with every creature home. Then nothing attacks and nothing is saved. This happened in 63 of the 125
   losses (157 decisions; 123 of them kept home an attacker with a positive worst gain; median life 5.5), against 4 of
   the 125 wins (13 decisions).
2. **One-shot attackers never look worth it.** Vrondiss's 5/4 Dragon Spirit token has "When this token deals damage,
   sacrifice it" (deck file, Vrondiss's enrage text). The preview shows it leaving even unblocked, so its own value (5)
   is subtracted from every outcome: unblocked it scores 5 damage − 5 = 0, blocked it scores below 0. Its worst gain
   was below 0 in 939 of 1,050 attack options in losses (540 of 751 in wins); it attacked 89 times in 125 losses.

Vrondiss itself had a worst gain below 0 in 888 of 1,396 options in losses (432 of 1,200 in wins): a symptom of the
board (bigger blockers across the table), not a rule to change; the commander-survives-every-block guard stays.

**Examples (practice seeds).**
- **2003** (Dáin won, 50 turns): at life 5 and then 4, Vrondiss (+2 to +4), Atarka (+12) and Thunderbreak Regent (+8)
  could each attack for a gain; the check said Dáin's board kills bot v1 even with all of them home, so all stayed
  home, three combats running. Bot v1 went to life 0 on turn 45.
- **2015** (Dáin won, 57 turns): the Dragon Spirit scored −1 to −8 in nine combats and never attacked; at life 12 and
  11 Wrathful Red Dragon (+5) and Skyship Stalker (+3) stayed home although the check still said bot v1 dies. Lost to
  21 commander damage.
- **2019** (Slow Samurai won, 69 turns): at life 10 and then 3, Wrathful Red Dragon (+5) and a Dragon Spirit (0) stayed
  home with the check still losing; life 0 two turns later.

**Rule changes planned (general, no card or deck names in code; profile role rows unchanged).**
- **R1, keep-home only when it saves:** before dropping anyone, check with every candidate home. If bot v1 would still
  lose (or the check can't tell past the cap, as before: all home), nothing is kept home on that check's account and
  the candidates attack as chosen. Otherwise as before: drop the lowest-value candidate while the check says it loses.
- **R2, a one-shot attacker is spent either way:** when the unblocked preview shows the attacker itself leaving the
  battlefield, its own leaving is not counted as a loss in any of its attack outcomes (it is spent whenever it deals
  damage, attacking or blocking). Everything else in the gain stays: what it kills, what else of ours dies, damage.
- **R3, found while testing R1 (not in the diagnosis above):** the keep-home check sent every blocker at the threat's
  attacker with the most power, so against two equal attackers it blocked one twice and let the other through, calling
  boards lost that two blockers would hold. Each blocker now takes the attacker with the most power that no other
  blocker has taken; only when every attacker it can block is taken does it join one. Without R3, R1 would attack out
  of such boards.

**As built (play 0.2.2, `bot-v1` 1.1.0, profile `default@1.1.0`).** R1-R3 in `BotV1Combat.cs`; trace fields
`KeepHomeHopeless` and `OneShot`. Profile: version only, no role row changed. Equip guard (O-23) and the 128-preview
cap kept; R1's all-home check is one more preview inside the keep-home reserve. Practice seeds 2000-2999 (CI, 1,000
games): bot v1 707 → **764** (76.4%); dain 178 → 190, frodo 224 → 226, slow_samurai 180 → 201, vrondiss 125 → **147**.
Each rule's share, Vrondiss seat (250 practice games, local, the rule taken out): without R2 138, without R1 and R3 132
(R1 leans on R3, which changes every keep-home check, so the two were taken out together).

## 13. 1.2.0 (P6: engine 0.3.52, decks 6932ea9)

Rulings: `rulings/ENGINE-2026-12-19-e6dc897-review.md` and `rulings/PLAY-2026-12-23-p6-repin-0.3.52.md`. Profile
`default@1.2.0`. No new decision rule beyond the ruled ones:

- **Scry (CR 701.22a):** each card judged alone against the board when asked. Keep a land while lands on the battlefield
  plus in hand are fewer than 5; keep a nonland if its mana value is at most lands on the battlefield + 1; bottom the
  rest. Kept and bottomed cards stay in library order.
- **Attack cost, block requirements:** the request's suggested answer. A costed attack the seat can't pay is found with
  `PreviewCombat` and those attackers are dropped, last first (`AttackCosts.cs`, CR 508.1h).
- **Choose source, choose objects, targets with `Min` above 1 or `Max` 0:** the first options in the engine's order
  (bot v1 never reads its seeded stream, §9 test 21).
- **Profile rows:** the new deck cards got roles by the rules of §3 (`profiles/default.json`). `cloudshift` and `rile`
  are `protect`, so the bot never casts them in its own turn's plan.

## 14. 1.3.0 (play 0.5.0: engine 0.3.60, decks 7a002ab)

No ruling; the coordinator's brief (early build). Profile `default@1.3.0`: Brave the Elements, Feat of Resistance and
Flawless Maneuver are `protect`; Path to Exile and Kitsune Dawnblade's trigger are `removal`. Abilities: Abandoned Air Temple, Dawn of Hope, Dragon's Hoard,
Karn's Bastion, Magda, The Lonely Mountain, Brainstone and Component Pouch's roll are `draw` (spare mana); Inventors' Fair, Opal-Eye's second and Selfless
Samurai are `never`. Triggers that ask a target: Bifur `protect`; Hammers of Moradin and the Sword of Fire and Ice
`removal`; Imperial Subduer's trigger is `removal` and Sigarda's Aid's is `protect`.

- **Look at the top cards (701.20e):** take the first eligible cards up to the maximum; nothing to the graveyard.
- **Choose a colour:** the one most of the opponents' permanents have. **A creature type:** the one most of the bot's
  creatures and creature cards in hand have. Ties and none: the engine's first.
- **Alternative cost:** the free one when payable, else the first payable one.
- **Proliferate (701.34a):** every own permanent listed, every opponent listed, never itself.
- **"Unless you pay" (118.12a, ward):** pay.

## 15. 1.4.0 (play 0.6.0: engine 0.3.69, decks 72270b2)

No ruling; the coordinator's brief (finish line after the Norn's Annex fix). Profile `default@1.3.0` unchanged: a new
card without a row in it is played by the general rules.

- **Mana in any combination** (1.24.0): all of the first colour listed.
- **Attack costs with {W/P}** (random agents too): the engine's suggestion, which since 0.3.67 takes the least life.
  If it would still take all of the payer's life, the attack is cancelled and only attackers that cost nothing attack
  that turn.
- **Modes:** the first legal ones, as few as allowed (at least one). **Gift:** none. **X:** the most offered.
- **Free cast:** the card with the highest mana value, each once a turn, then nothing.
- **Convoke:** the engine's suggestion with its creatures. **Look groups:** one card for each group where possible.
- **An Aura entering without being cast:** on a permanent the bot controls when it can.
- **Profile `default@1.4.0`:** `haven_of_the_spirit_dragon#1` = never (no change in play: an ability without a row was
  never activated), `ossification` and its trigger = removal (cast when an opposing creature is worth exiling),
  `return_to_nature` = never (it cannot hit creatures, and without care the bot would destroy its own artifact),
  `tyvar_s_stand` = protect (never cast in bot v1). These change play, so the finish line was rerun on seeds 9000-9999.
- **Look with a least number or two destinations:** bot-v1 takes one card per group and leaves them in the hand.

## 16. 1.4.1 (play 0.7.0: engine 0.3.70, decks 8bfadfb)

- **Profile `default@1.4.1`:** `cori_mountain_monastery#0` = never (no change in play: an ability without a row was
  never activated), `winds_of_abandon` = removal (cast when an opposing creature is worth exiling, at the biggest
  threat). The second changes play, so the finish line was rerun on seeds 11000-11999.

## 17. 1.5.0 (play 0.8.0: engine 0.3.76)

- **Attacks the engine requires** (508.1d, goad): a creature that must attack goes to one of its players or
  planeswalkers, else where the engine's suggestion sends it; a costed attack is taken back the same way.
- **A creature the bot goaded** attacks someone else while it can (701.15b).
- **Planeswalker attackers limit** (508.1c): no planeswalker gets more attackers than the request allows.
- **Choices made for another player** (`ForPlayer`): the bot picks its own best and the other player's worst.
- **"Up to one target":** removal wants an opposing permanent, protection an own creature.
- **Hideaway** (702.75a): the card with the highest mana value. **A face-down look at the top card:** exile it when it
  is neither castable now nor a land the hand is short of.
- **New role rows** for the 0.8.0 decks, in `profiles/default.json` (classes, planeswalkers, hideaway and the other new
  abilities). Two new role words: `boost` (cast in a main phase, ahead of other spells when the bot has a creature) and
  `removalTapped` (removal that only takes a tapped creature).

## 18. 1.6.0 (play 0.9.0: engine 0.3.79)

- **Sneak** (702.190): cast when the returned attacker is small or has an ability on entering, never when it hits
  harder than the creature coming in; the attacker returned is the one with the least power whose player or
  planeswalker is worth hitting. A sneak card is held in the first main phase while an attack can carry it.
- **The crown** (CR 726): an attack that can reach the monarch prefers them, and a creature that keeps the monarch's
  crown stays home.
- **Strionic Resonator:** used only when a second copy of the waiting trigger helps the bot.
- **New targets** (707.10c): all are kept unless a change moves harm off the bot's own things.
- **Wyll's Reversal** is never cast: using it badly is worse than holding it.
- **An Aura or an Equipment trigger with no role row** takes the bot's best creature (`boost`).

## 19. 1.7.0 (play 0.10.0: engine 0.3.83)

- **A prepared creature's copy** is cast like any other spell. A copy that takes a card from a graveyard (Restore
  Relic) takes the one with the highest mana value.
- **Summon: Yojimbo, chapter I** is removal: the biggest threat among the offered permanents.
- **An attack tax** changes nothing in how attacks are chosen: an attack bot v1 would not make for free is not paid for.

## 20. 1.8.0 (play 0.11.0: commander damage, CR 903.10a)

Read from the seat's own view, one total per commander: two commanders' damage is never added together. A commander's
**threat** is `t² / 40` (whole numbers), where `t` is what bot v1 has taken from it plus its next hit (power, doubled
by double strike), at most 21: nothing below 7, 4 at 14, 11 at 21.

- **Blocking.** A preview that says bot v1 loses still starts the chump blocks, and a commander that would reach 21 is
  chumped before any bigger damage, with bot v1's own commander when nothing else can block it. A value block counts
  the threat on top of the attacker's value when it stops some of that commander's damage: a trade where value plus
  threat beats the blocker's value, and last, a blocker given up when the threat alone beats it.
- **Removal.** Targets are ranked, and the removal patience judged, by value plus threat.
- **Attacking.** A commander goes first for an opponent its next hit would take to 21. The attack must still pass the
  safety checks of §5; if it fails them there, the usual opponent is tried.

## 21. 1.9.0 (play 0.13.0: engine 0.3.87)

- **A creature type chosen as a permanent enters** (Herald's Horn, Door of Destinies) is the offered type that most of
  the bot's own cards have, over its battlefield, hand, command zone and graveyard. Before, it was the first one listed.
- **"You may" rows** match by the asking card alone: the engine's sentence opens with what set the ability off.
- **Commander double strike** counts both hits in §20. It counted one (the keyword's name was matched wrongly).
- Sums of the engine's numbers are held at ±1,000,000,000, as the engine holds each of them.

## 22. 1.10.0 (play 0.14.0: engine 0.3.88)

- **A refused attack** is answered with the engine's `Suggested` attack, only where the request has an attack group: the
  group counts free attackers only (R-13), so a declaration that pays to attack can be refused. `random-1` and
  `random-2` do the same (1.8.0).

## 23. 1.11.0 (play 0.14.0)

- **Refused new targets of a copy** (`ChooseCopyTargets`, e.g. "only one target for each opponent") are answered once
  with an empty list, which keeps the old targets. `random-1` and `random-2` do the same (1.9.0). Counted with the
  refused targets that were retried.

## 24. 1.12.0 (play 0.20.0: engine 0.3.95)

- **A proposed loop** (`LoopAnswer`, CR 732.2b) is accepted as it is: neither a round nor a place to stop at. The bot
  never proposes one. `random-1` and `random-2` do the same (1.10.0), and draw nothing for it.
