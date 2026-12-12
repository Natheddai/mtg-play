# Play review — interface step UI-2 (play 0.1.10), PR 11

Date: 2026-12-12 · **Builder model: none** (a review verdict; the next Play slice commits it verbatim first). Reviewer model: Opus. Ruling built: `PLAY-2026-12-12-ui-slice2.md` as amended (PRs 46, 47, 48, 52, 54). Roadmap: milestone 4 (play against bots).

**In plain terms:** approved and merged. Your screen now has a game log beside the board, a combat panel showing who attacks whom and who blocks, the commander damage you've dealt each opponent, card text for anything in a graveyard or exile, and plain search wording ("take up to 1 card. You may take none.", "Matching card 1, 2…", a "Take none" question). Sunblade Samurai's Channel reads "Use Sunblade Samurai from your hand". The two GitHub security fixes are in. Version 0.1.10 is in the project folder; it reaches your laptop and Mitch only when a session on each computer copies it.

## Verdict: approved
- **PR:** https://github.com/Natheddai/mtg-play/pull/11, head `6fce550` (code `8360cf6`), report `reports/2026-12-12-8360cf6.md`. Merged as `ffebf17`, guarded on the reviewed head.
- **CI on `6fce550`:** push and pull_request runs, `build-test-run` Windows + Linux, `cross-os`, `docs-lint` on each (8/8 green).
- **Verbatim:** the three rulings equal `mtg-reviewer` `main`.
- **§1 (UI-1 finding 1):** Host, Origin and JSON checks, each with its own ablation shown failing. The switch that turns a check off is set only by tests.
- **§1b workflows:** every `${{ inputs.* }}` is gone from `run:` scripts (reviewer grep of all three files); inputs arrive through `env:`, numbers typed and checked, agent names checked against the runner's own `agents` command. Pins re-resolved by the reviewer with `git ls-remote`: checkout v4.4.0 `11d5960a…`, setup-dotnet v4.3.1 `67a3573c…`, upload-artifact v4.6.2 `ea165f8d…`, download-artifact v4.3.0 `d3f86a10…`, each equal to `v4` today. `permissions: contents: read` in all three. Dispatch evidence: `long-run` and `mixed-run` games 4 succeed; agents `random-2;true` fails at the check step on both systems.
- **§2 log:** built from the human seat's `View()` and `CardFacts` only; P2 non-interference test with ablation; kinds not reached by the pinned decks listed; the "built from what you can see" note shown.
- **§3, §4:** combat panel from `AttackingPlayer`/`BlockingAttackers`; "Commander damage from you" per opponent; graveyard and exile cards open their text.
- **§4b (checked in the code, as the coordinator asked):** the heading from `Min`/`Max` (`SearchHeading`: "take N", "take up to N … You may take none.", "take M to N"), the engine's purpose kept on a second line, "Matching card n" labels with the hint that the next engine update names them, "Take none" with "Take no card from this search?" Yes / Back, and "Use <name> from your hand" with "(ability n)" above index 0.
- **Ablation (reviewer):** the page's hand label back to "Activate <name>" → `FAIL §4b ui: … app.js: Use <name> from your hand, keeping (ability n)`; restored, it passes.
- **Screenshots:** none (no browser in the builder's workspace); the amended fallback is followed, a test named for each of the four. The user's Windows try is the visual check.
- **Windows screen:** published to the project folder with sizes and sums; `MtgEngine.dll` equals the relay. PC copy (O-18) not done.

## Findings (none block)
1. **Ruling order:** the builder committed UI-2 at 03:00:47, seconds after the reviewer's PR 54 amended it in place (merged about 03:00:30), and re-committed the amended text after the code. The reviewer's check before PR 54 did not re-look at Play branches; from now on, re-check the builder repo's branches immediately before merging an in-place amendment.
2. **For the engine (carry to the next Play-facing engine ruling):** an exiled card's `CardView` carries no owner (the page says "the engine does not say yet"); O-12a (seat-filtered event history) and O-12b (search card names, already in the card-text ruling) stay open.
3. **Model:** built on Opus as ruled.
