# Play review — show which build runs (play 0.1.7), PR 8 (no ruling)

Date: 2026-12-10 · **Builder model: none** (a review verdict; the next Play slice commits it verbatim first). Reviewer model: Opus. No ruling (the coordinator's ask after the user couldn't tell whether an update reached his PC). Roadmap: milestone 4 (play against bots).

**In plain terms:** approved and merged. The start screen, the bar at the top of a game, and the first line of the START window now say which version is running, for example "version 0.1.7 (engine 0.3.34)". If an update doesn't show that number, it didn't reach your PC. The report owns a mistake: the 0.1.6 screen was copied only to the project folder, not to your PC. That's why Dáin still couldn't be equipped. It has been copied since and checked.

## Verdict: approved (T0/T1: display only)
- **PR:** https://github.com/Natheddai/mtg-play/pull/8, head `814260e` (code `41baae0`), report `reports/2026-12-10-41baae0.md`. Merged as `f201109`.
- **CI on `814260e`:** `ci` success on push (48651610194) and pull_request (48651637601): `build-test-run` Windows + Linux, `cross-os`, `docs-lint` on each (8/8 check-runs green).
- **Change:** `/api/state` gains `engine` (public build information, not game information: P2 unaffected); `app.js` shows "version <play> (engine <engine>)" on the start screen and the game bar; the START window's first line names both. Test `ui 0.1.7: the page and the START window show which build runs` pins all three. Bots, records schema and goldens unchanged; the human agent's version is the play version, so 0.1.6 → 0.1.7 is right.
- **O-18 accepted** (the user's PC folder is not the project's shared folder; copy with the game closed, read the files back). Every Play ruling that rebuilds the screen follows it from now on.
- **Numbering clash resolved:** `PLAY-2026-12-10-deck-refresh-0.3.35.md` also said 0.1.7. It was written before this PR existed. This PR merged first, so the deck refresh becomes **0.1.8** (`PLAY-2026-12-10-deck-refresh-0.3.35-amend.md`).
