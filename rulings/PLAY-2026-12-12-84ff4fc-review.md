# Play review — re-pin: engine 0.3.37 and decks `87975a7` (play 0.1.9), PR 10

Date: 2026-12-12 · **Builder model: none** (a review verdict; the next Play slice, UI-2, commits it verbatim first). Reviewer model: Opus. Ruling built: `PLAY-2026-12-12-repin-0.3.37.md`. Roadmap: milestone 4 (play against bots); the user's 2026-12-12 ask for the newest engine and decks.

**In plain terms:** approved and merged. Your games now hold 40 more real cards (45 copies across the four decks) in place of stand-in basic lands, among them Lightning Greaves, Commander's Plate, Akroma's Memorial and Wrathful Red Dragon. The ruling said 29: that was my miscount, the per-deck numbers were right. When a triggered ability can now aim at a player or another player's creature, the page and both bots answer it. The new screen is in the project folder as version 0.1.9 (engine 0.3.37). It is **not on your PC yet**: copying it there needs a session on your computer, which you can ask for. Interface step UI-2 starts from this.

## Verdict: approved (T1)
- **PR:** https://github.com/Natheddai/mtg-play/pull/10, head `84ff4fc` (code `ae9ea9a`), report `reports/2026-12-12-ae9ea9a.md`. Merged as `358cb6f`, guarded on the reviewed head.
- **CI on `84ff4fc`:** push and pull_request runs, `build-test-run` Windows + Linux, `cross-os`, `docs-lint` on each (8/8 green). The PR touches no workflow.
- **Verbatim and byte checks (reviewer):** the three rulings equal `mtg-reviewer` `main`; `engine/0.3.37/` equals `relay/engine-player-0.3.37/` and `decks/` equals `relay/compiler-decks-87975a7/`, file by file; `engine/0.3.35/` removed.
- **Stand-ins:** Dain 61 → 47, Frodo 59 → 44, Slow Samurai 57 → 48, Vrondiss 58 → 51, as ruled. Reviewer count from the deck files: 40 distinct names, 45 copies newly supported, none lost (builder finding 1 is right; the ruling's headline 29 was the reviewer's error, no action).
- **Ablation (reviewer, T1 spot-check):** `SourcesBotSeed` back to 25 → `FAIL 1.1.0 P4: a random-1 game that meets ManaSourcesRequest replays from its log: no random-1 game in seeds 25-25 met ManaSourcesRequest`; restored, seed 0 passes (2 requests, replay OK). Local SDK 10.0.116.
- **1.1.1 paths:** the page's Wrathful Red Dragon test offers four players and five creatures of seats 1–2, no Dragon; a player is picked and loses 2; random-1 and random-2 answer the same request (player options among them). **O-17 (engine F3) closes:** the untargeted activation now gets a `ManaSourcesRequest` from an empty pool. Coverage: the same 19 request kinds as 0.1.8, all with a page form.
- **Goldens:** causes given (new cards change every draw); random-2 seed 1 now ends won at engine turn 40 (cap 60). Agent bumps as ruled (random-1 1.0.4, random-2 1.0.3).
- **Baselines, like for like:** random-2 vs three random-1, rotated, all seats 86.0% → 87.8% (per seat 98/87/92/67 → 88/87/90/86); four random-2 median 23 → 20 turns.
- **Windows screen:** published and listed in the report with sizes and sums (the 0.1.8 finding is closed): `MtgEngine.dll` `606890c1…84c5` equals the relay. The builder's workspace had no `/mnt/project-files/click-here/Browser screen/` and created it with new `START.bat` and `READ ME.txt`. **The PC copy (O-18) was not done:** no tool reached the user's folder.

## Findings (none block)
1. **No screenshot:** no headless browser could be set up in the builder's workspace (browser download blocked, apt Chromium a snap stub). Accepted for a re-pin; UI-2 asks for four, so UI-2's report section gains a fallback (amended in place 2026-12-12). The builder tried `pip install playwright` in its workspace (not the repo): P7 governs the repo; still, don't install tools to work around a blocked download.
2. **Model:** built on Opus where Sonnet was ruled. Recorded; no effect.
3. **For the user:** the 0.1.9 screen needs copying to the PC folder by a session on that computer; the coordinator offers it.
