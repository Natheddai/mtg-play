# Play review — auto-pass and target hint (play 0.1.5), PR 6

Date: 2026-12-10 · **Builder model: none** (a review verdict; the next Play slice commits it verbatim first). Roadmap: **milestone 4** (play against bots), the user's direct asks after the first human playtest. No ruling (user's asks).

**In plain terms:** approved. The page now passes for you only when the engine offers nothing you could actually do: just Pass, tapping lands or other mana abilities, or cards the engine itself says you can't pay for even by tapping everything. Anything you could afford (a land drop, a castable spell, an equip), and every attack, block, target or other choice, still waits for you. A checkbox turns auto-pass off. Once you pick a target, the prompt now tells you to press "Confirm targets"; that is the likely reason Basilisk Collar seemed not to equip Dáin.

## Verdict: approved (T1)
- **PR:** https://github.com/Natheddai/mtg-play/pull/6, head `f1aa611`, report `reports/2026-12-10-6b26fd2.md`. Play 0.1.4 → 0.1.5 (human agent behaviour changed; bots unchanged).
- **CI on head `f1aa611`:** success on both runs (push 48486991792, pull_request 48487015133): build-test-run Windows + Linux, cross-os, docs-lint, 8/8 check-runs green.
- **Auto-pass never decides a real choice.** `Prompts.NothingToDo` is true only when every offer besides Pass is `ActivateManaAbility` or flagged by the engine neither `Payable` nor `Affordable`; it reads engine flags only (P2 holds, no rules logic). The page acts only on `PriorityActionRequest` (CR 117.3d: passing is the only act taken), re-checks the request id before answering, and stops at game end. Declare attackers/blockers, targets, modes and every other request kind are never auto-answered. Test `ui 0.1.5: auto-pass flag` pins the offers that must stop it (land drop, affordable spell, affordable equip).
- **Mana abilities alone are not a real choice here:** mana empties between steps (CR 106.4, 500.5) and no deck card's mana ability has another effect. **Note:** a future card with a side-effect mana ability (e.g. one that also deals damage or triggers on tap) would be passed over; the user can untick. Not a blocker.
- **Dependency:** auto-pass trusts the engine's `Affordable`. If the engine ever misses a way to pay (alternative or reduced costs), auto-pass would skip a real option. Record if seen in playtests.
- **Basilisk Collar finding:** accepted as a page trap, not an engine bug (equip is sorcery-speed, CR 702.6a; 90 target requests, 0 rejections, seeds 0–9). Not confirmed against the user's own game (O-14).
- **O-16 confirmed against the CR** (`docs/cr/MagicCompRules_20261106.txt`): 103.8c "In all other multiplayer games, no player skips the draw step of their first turn." Commander four-player games are covered; skipping the first player's turn-1 draw is an engine bug. Goes to the engine queue.
- O-14 (saved games keep no decisions) and O-15 (no cancel; engine ask) accepted as open items.
