# Play ruling — deck refresh: engine 0.3.35 and decks `2c236a8` (new Equipment and spells on the screen)

Date: 2026-12-10 · **Builder model: Sonnet** (a routine re-pin: no new request kind, `PlayerApi` unchanged at 1.1.0, no agent rule change). Fresh thread. Roadmap: milestone 4 (play against bots), the user's 2026-12-10 ask to keep building the card pool; also the re-pin bot v1 step 2 needs.

**In plain terms:** this puts the newly playable cards in your games: Embercleave and Mithril Coat (Dain); Mithril Coat, Forebear's Blade and Maul of the Skyclaves (Frodo); Mithril Coat (Slow Samurai); Mithril Coat and Withstand Death (Vrondiss). They replace the basic lands that stood in for them. Equipment that attaches itself asks you which creature to attach it to, the same way other targets are chosen now. It costs one Sonnet session, and the rebuilt screen lands in your Click here folder. What could go wrong: the random bots' recorded games change (expected; reported per file). Nothing is needed from you until the screen is rebuilt; then play a game with one of these cards and say what feels wrong.

## 0. Before starting
1. **Depends on:** this ruling, `PLAY-2026-12-10-repin-review.md`, `relay/engine-player-0.3.35/` and `relay/compiler-decks-2c236a8/` on `Natheddai/mtg-reviewer` `main`. Bot v1 step 2 is not in this slice (it waits for the combat preview).
2. Branch from `origin/main`. Commits, in order: `PLAY-2026-12-10-repin-review.md` verbatim to `rulings/`; this ruling verbatim; the re-pin (unchanged bytes, sums test); goldens and code if any; then `HANDOFF.md` and the report.
3. Play version **0.1.7**.
4. Push, open a pull request against `main`, wait for CI on its head (every job, both systems). Then the Windows screen (§4). Then stop.

## 1. Re-pin
- **Engine:** `relay/engine-player-0.3.35/` → `engine/0.3.35/` byte-for-byte with `SHA256SUMS` and `SOURCE.txt`; the sums test points at it; remove `engine/0.3.34/`; `EnginePin` 0.3.35. `PlayerApi` stays **1.1.0**; `PLAYER_API.md` is unchanged from 0.3.34 (check with `cmp` and say so).
- **Decks:** `relay/compiler-decks-2c236a8/` → `decks/` byte-for-byte. The decks are stamped engine 0.3.35. If any deck fails to load, stop and report it. The stand-in test's expected counts change: give old → new per deck (expected: Dain −2, Frodo −3, Slow Samurai −1, Vrondiss −2, matching the compiler's deck line; a different number is a finding).
- No agent's decision rules change. If an agent's records change, it is the engine and decks only: bump its patch version anyway (random-1 1.0.2 → 1.0.3, random-2 1.0.1 → 1.0.2) and say so.

## 2. Tests and records
- **Coverage:** the UI coverage test (random-2, 100 games) and the random-1 P4 game still pass; list any request kind newly met (the self-attaching Equipment raises the existing trigger-target request; Withstand Death the existing spell target request). A kind with no page form is a finding: stop and report it.
- **One scripted page game** that casts Maul of the Skyclaves or Mithril Coat with two creatures you control: the page asks which creature, and the Equipment attaches to the one chosen. Use the pinned decks' own cards, as the 0.1.6 Collar test did. If the scripted setup can't reach that board, say so and test what it can reach.
- **Goldens** regenerated (`records-seed0-2`, `records-random2-seed0-2`, the page's scripted file), each with what changed and why (the new cards, the engine), not just "regenerated".
- **Baselines (O-1), measured like for like:** four random-2; random-1 vs itself; random-2 vs three random-1 **with random-2 rotated through all four seats** (100 games per seat, or the `mixed-run` workflow), giving per-seat and all-seat numbers. Compare with 0.1.6's numbers measured the same way (re-run 0.1.6 if needed). This replaces the seat-0-only line (finding in `PLAY-2026-12-10-repin-review.md`).

## 3. Report
Starts with `git log -3 --oneline` and `git status --short`. PR link, head SHA, CI line (both systems, every job). The re-pin sums and the `PLAYER_API.md` comparison. Stand-in counts old → new. Record changes per golden with causes. Baselines old → new, per seat and all seats. One screenshot (headless Chromium) of the page asking where to attach the Equipment, under `reports/ui-decks-0.3.35/`. Mistakes and failures (standing rule). Engine findings for the reviewer to carry.

## 4. The Windows screen (after CI is green)
As in `PLAY-2026-12-10-repin-0.3.34.md` §5: publish like CI's Windows job (`-r win-x64`, framework-dependent), then replace the program files, `MtgEngine.dll` and `decks/` (with `SHA256SUMS` and `SOURCE.txt`) in the project's shared folder `/mnt/project-files/click-here/Browser screen/`. Keep `START.bat`, `READ ME.txt` and `web.config` unless they name a version or path that changed. List the files with sizes, and the sha256 of `MtgEngine.dll` and `MtgPlay.Ui.dll`. The user already has the .NET 10 runtime: never tell them to install anything.
