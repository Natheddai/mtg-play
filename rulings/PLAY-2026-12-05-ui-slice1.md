# Play ruling — interface slice 1 (UI-1): play a game in the browser by clicking

Date: 2026-12-05 · **Builder model: Opus** (a new use of the player surface across a process boundary: P2's hidden-information line now runs through HTTP, and P5 and P7 change for the human seat). Fresh thread. Roadmap: **milestone 4** (play against bots), its interface built early alongside milestone 3 (user, 2026-12-05). Decision record: `PLAY-2026-12-05-human-seat-interface.md`.

**In plain terms:** this is the first version you can actually play. You start one program on your PC, a page opens in your browser, and you play a 4-player Commander game in seat 1 with one of your four decks against three random computer players using the other three. You see the battlefield, your hand, everyone's life, cards on the stack; you click a card in your hand to play it, click a land to tap it, and click buttons for everything else (mulligan, targets, attackers, blockers). Cards show as labelled boxes (name, cost, type, power/toughness, text on hover), not pictures. The opponents play randomly for now; bot v1 replaces them in a later slice. It costs one Opus session. What could go wrong: some prompts will be plain lists of buttons rather than pretty, and the opponents act instantly so you won't see what they did between your turns until slice 2 adds a game log. **Needed from you:** install Microsoft's free ".NET 8 ASP.NET Core Runtime" (x64) once, try it, and say what feels wrong. Your hands-on try is the slice's real test.

## 0. Before starting
1. **Depends on:** this ruling and `PLAY-2026-12-05-human-seat-interface.md` on `Natheddai/mtg-reviewer` `main`; mtg-play `main` at or after PR 1's merge (`888e6dc`). **Bot v1 step 2 goes first if it is ready** (its relay, the engine combat preview, is on `main`): then stop and say so. Otherwise this slice runs; if the preview arrives mid-slice, finish this slice first.
2. Branch from `origin/main`. Commits, in order: `PLAY-2026-12-05-human-seat-interface.md` verbatim to `rulings/`; this ruling verbatim; `rulings/play/CLAUDE.start.md` verbatim as `CLAUDE.md` (it gains the interface line and command; `PLAY-2026-12-05-bot-v1-review.md` stays for bot v1 step 2 to commit); then the build; then `HANDOFF.md` and the report.
3. **No re-pin.** Engine `engine/0.3.32/` and `decks/` from `compiler-decks-cb453d1` stay. Play version **0.1.3**.
4. Push, open a pull request against `main`, wait for CI on its head (every job, both systems). Then stop.

## 1. The program
- **`src/MtgPlay.Ui`**, `Microsoft.NET.Sdk.Web`, referencing `src/MtgPlay`. No `PackageReference`; `nuget.config` stays cleared. Static files (`wwwroot/`: one HTML page, one CSS file, one JavaScript file, hand-written, no frameworks, no build step, nothing loaded by URL from outside the machine).
- Started as `dotnet run --project src/MtgPlay.Ui -c Release` (options: `--port`, default 5170; `--no-browser`). Listens on **`http://127.0.0.1:<port>` only**; on start it prints the address and opens the default browser (`UseShellExecute`; skipped with `--no-browser` and when no desktop is available).
- **Start page:** choose your deck (Dain, Frodo, Slow Samurai, Vrondiss; default Frodo) and a seed (a number field, default 0; a "new seed" button adds 1). You take seat 0; the other three decks take seats 1–3 in a fixed order; opponents are `random-2`. One game at a time.
- **Hosting:** the server owns the `GameEngine` and the loop (the runner's role, `Runner.cs`/`EngineAccess.cs`). Bots answer as in the runner, with their seeded streams; when a request is pending for seat 0 the server waits for the page. The game's caps are the runner's defaults.

## 2. The P2 line through HTTP
- The page's only data source is `GET /api/state`: built **only** from seat 0's `PlayerSeat` (`View()`, `Pending()`, `CardFacts` of each definition the view or the request names) plus the game's id and seed (the seed is shown to the user to reproduce a game; it is the human's own choice, not hidden information). The page's only write is `POST /api/answer` (an answer to the pending request, by the indices of the options the request lists) and `POST /api/concede`.
- One file builds the state JSON (`HumanSeatView` or similar) and takes a `PlayerSeat`, nothing else; the P2 source test extends to it (no runner-only name in it).
- **Non-interference test:** two games set up with the same seed that differ only in the order of seat 1's library (swap two cards below the opening hand) give byte-identical `/api/state` bodies for seat 0 through the mulligan and first turn. Ablation: add one opponent hand card's object id to the state (on the runner's side, test-only) and the test fails.

## 3. What the page shows (slice 1)
- **Each opponent:** name, deck, life (large), hand size, library size, commander (in command zone or not), commander damage dealt to you, graveyard count (click to list names). Lost/left players greyed.
- **Battlefield:** each player's permanents in their own area; lands in a row apart from nonlands. A card box: name, mana cost, type line, P/T (and damage marked), keywords, +1/+1 counters, attachments; tapped cards turned sideways; summoning-sick creatures marked; attacking/blocking marked during combat. Full card text (`CardFacts.Text`) on hover or click-and-hold.
- **You:** life, library size, mana pool, your hand fanned along the bottom, graveyard and command zone.
- **The stack:** each item with its card name, controller and target names.
- **Turn bar:** turn number, active player, step, who has priority.
- **The prompt:** one line saying what the engine is asking, in plain words per request kind, and the buttons for it.
- **End of game:** winner and reason (`Status`), the replay check result (P4), and a "new game" button.

## 4. Clicking (every answer is one of the request's listed options)
- **Priority:** each `AvailableAction` is attached to its card: a hand card glows if `Payable` or `Affordable`, a permanent glows if it has an offered ability; clicking it chooses that action (several actions on one card → a small menu with the engine's ability sentence). Not-affordable offered actions are shown dimmed and still clickable (the engine decides). A **Pass** button (labelled with what passing does now, e.g. "Pass (go to combat)").
- **Paying:** clicking an `Affordable` but not `Payable` card offers "tap mana for me": the page submits the engine's own `ManaPlan` steps one at a time, then the cast, each only if the then-pending request offers it (stop and show the request otherwise). Tapping lands yourself by clicking them works too. Play computes no payment.
- **Every other request kind** the pinned decks raise gets a click answer: mulligan (keep/mulligan), bottom cards (click cards in hand), targets (click the highlighted cards or players), mana choice, attackers (click creatures, then a defending player for each), blockers (click a blocker, then an attacker), discard, optional effects (yes/no), trigger order, replacement order, commander zone choice, search library (the listed cards), the blocker-order request. Where a kind has no board-based form yet, a list of buttons built from the request's options is fine for slice 1. **Coverage test:** every request kind random-2 meets in 100 seeded games with the pinned decks has a page form; list them in the report. A kind with no form: the page shows its name and a Concede button, never a text box.
- **Rejected answer:** the engine's reason is shown and the request asked again (P5 amendment). Counted as the human seat's `rejections`.
- **Concede:** `LeavePlayer(0)` (104.3a); the bots then play to the end and the record is written.

## 5. Records, determinism, replay
- At game end the server writes one `play-record/2` line to `out/human-games.jsonl` (append): agent `human`, `agentVersion` the Play version, `profile` null. No new record key; if one turns out to be needed, stop and say so (record schema changes are design).
- **P4:** `VerifyReplay()` at game end; shown on the end screen and in the record.
- **P3:** the same seed and the same human answers give the same game. Test: a scripted clicker (always the first listed option, through the same HTTP calls the page makes) plays seeds 0–2 to the end; the records are byte-identical across two runs and across Windows and Linux (add the three lines to the `cross-os` comparison as a second file).
- `docs/INVARIANTS.md`: P2 names the state file; P5 gains the human-seat paragraph; P7 names `Microsoft.NET.Sdk.Web` and the `127.0.0.1` listener as allowed (this ruling); each with its test. Headings unchanged.

## 6. Tests and CI
- Suite (both systems): the non-interference test with its ablation; the scripted full games (seeds 0–2, `endedBy` and `replayOk` checked, `rejections == 0`); the request-kind coverage test; a test that the server binds only to `127.0.0.1`; a test that `wwwroot/` contains no `http://` or `https://` reference except `127.0.0.1`; the existing P1/P7 package test passing with the Web SDK.
- CI's Windows job also runs `dotnet publish src/MtgPlay.Ui -c Release -o out/ui` (framework-dependent, the decks and engine copied beside it) and uploads it as the artifact `mtg-play-ui-windows`, with a `START.txt` saying in three lines how to run it.
- **Screenshots:** with the headless Chromium in the builder's container (not a repo dependency, not in CI), take three screenshots at seed 0 (the mulligan, your first main phase with a land and a spell offered, a combat with attackers declared) and commit them under `reports/ui-1/`, linked from the report.

## 7. Report
Starts with `git log -3 --oneline` and `git status --short`. The PR link, its head SHA, the CI line (both systems). The screenshots. The request kinds covered and how each is answered. How the user starts it on Windows, step by step (download the artifact, install the runtime, double-click). Mistakes and failures (the user's standing rule). What the page wanted that the surface lacks (e.g. what the opponents did between your decisions, a target count, ability descriptions), in the last section, for the reviewer to carry to the engine.
