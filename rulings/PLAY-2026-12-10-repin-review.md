# Play review — re-pin to engine 0.3.34, `ManaSourcesRequest` (play 0.1.6), PR 7

Date: 2026-12-10 · **Builder model: none** (a review verdict; the next Play slice commits it verbatim first). Reviewer model: Opus. Ruling built: `PLAY-2026-12-10-repin-0.3.34.md`. Roadmap: milestone 4 (the user's playtest), and the re-pin milestone 2 needs.

**In plain terms:** approved and merged. The page now asks "Pay {2} for Basilisk Collar: your pool has nothing. Tap mana:" with a "Tap for me" button, or you click the glowing lands and press Pay. Equip on the Collar offers Dáin while Dwarven Mauler is out. Your Frodo v2 list is in, and in four-player games the first player now draws on turn 1. The rebuilt screen is already in your Click here folder. One correction to the report: the computer-player win rate didn't really jump from 80% to 93%. Those two numbers measured different things (details below). Like for like, nothing meaningful changed.

## Verdict: approved (T1 + the page's new prompt)
- **PR:** https://github.com/Natheddai/mtg-play/pull/7, head `876cb12` (docs only after code `ccfe981`), report `reports/2026-12-10-ccfe981.md`.
- **CI on head `876cb12`:** push run 48602535018 and pull_request run 48602696607, both success: `build-test-run` Windows + Linux, `cross-os`, `docs-lint` on each (8/8 check-runs green). Code head `efae415` was green too (runs 48600501785, 48600546321).
- **Verbatim and byte checks (reviewer):** both rulings and `CLAUDE.md` equal `mtg-reviewer` `main`; `engine/0.3.34/` equals `relay/engine-player-0.3.34/` file by file; `decks/` equals `relay/compiler-decks-6a51e39/` file by file.
- **The change is small and stays on Play's side of the line.** Bots answer `ManaSourcesRequest` with the engine's `Suggested` (`RandomTable`, one case); random-1 1.0.1 → 1.0.2, random-2 1.0.0 → 1.0.1, both bumped and both causes stated. The page's `sources` mode writes only the request and the seat's own battlefield (P2); the engine judges every answer (P5). Auto-pass never answers it. Screenshot `reports/ui-repin/1-collar-dain-tap-mana.png` shows the Collar/Dáin prompt as ruled.
- **Tests:** the Collar onto Dáin through the page's HTTP surface with the pinned Dain deck's own cards (Dáin and the Mauler both offered on an empty pool; Tap for me attaches the Collar; replay OK; 0 rejections). A random-1 game (seed 35) that meets the request and replays (P4). The page's form and its guard.
- **Goldens:** changes explained per file (first draw at four seats, CR 103.8c; Frodo v2 and the other deck changes; new targets), not just "regenerated".
- **Retired random-1 proof: accepted.** It asserted that 0.1.1's records equal today's except engine and digest, which only holds while the engine's games don't change. CR 103.8c and 601.2g change them by design (3,451 fields). P4 (every game replays) and P5 (0 rejections over 100 random-2 games) still pin the agents. `docs/INVARIANTS.md` P5 says why.
- **O-17 (engine F3)** recorded; it is in the next engine ruling's scope.

## Finding (fix in the next slice's HANDOFF; not a blocker): the 80% → 93% baseline isn't like for like
The old "80%" (O-1, CI `mixed-run` 47468033503) is the **mixed-run workflow's average over the four seat positions** of random-2. The new 93% is random-2 **in seat 0 only**. Reviewer re-runs (100 games each, seed 0, `--parallel 4`):

| random-2 seat | main (0.1.5, engine 0.3.32, decks cb453d1) | PR 7 (0.1.6, 0.3.34, 6a51e39) | PR 7 with the old decks |
|---|---|---|---|
| 0 | 88% | 93% (reproduces the report) | 92% |
| 3 | 64% | 57% | — |

So seat 0 gained about 5 points and seat 3 lost about 7. That fits the first-turn draw: seat 0 used to skip it, and now no one does (103.8c). The deck change is not the cause (92% with the old decks). The O-1 line should give seat-0 and all-seat numbers separately, measured the same way each time (or by the `mixed-run` workflow). Bot v1's finish line (≥ 70% vs three random-2) already rotates bot v1 through the four seats (250 games each, `PLAY-2026-12-05-bot-v1-step2.md`), so it is the all-seat measure; compare it only with all-seat baselines.

## Next
Merged by this review thread once this verdict was written (CI green on the head, standing rule). Bot v1 step 2 still waits for the engine's combat preview (`PlayerApi` 1.2.0).
