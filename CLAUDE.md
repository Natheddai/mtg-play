# MTG play — Start

C# / .NET headless game runner, bots, and a local browser interface for a human seat, that play Commander on a separate rules engine (`MtgEngine.dll`, a binary the reviewer relays to you; never source). This doc is **Start**: read every session, first, before anything else. It carries no state — no version numbers, no commit hashes, no open items — enforced by the `docs-lint` CI job (slice 1 builds it). If a line here would be wrong after the next slice, it belongs in `HANDOFF.md` (State). The full text of every hard rule below, with its tests, lives in `docs/INVARIANTS.md`.

## Session start (and again after any resume)
1. `add_repo` `Natheddai/mtg-play` (push) and `Natheddai/mtg-reviewer` (read) if not attached. Refused → tell the user which repo, and to check the Claude GitHub App row in claude.ai's GitHub settings. Never work around it.
2. On your working branch run `tools/session-check.sh`. It checks State freshness, the push dry-run and CI, and prints one line. Put that line first in your first reply. Read further only if it fails: it names what failed. CI runs on pull requests and on pushes to `main`, not on branch pushes; "not run yet" is a valid result, a bare "ok" is not.
3. Read `HANDOFF.md` (**State**: current version, ruling, open items `O-n`).

## Hard rules
Each line is the exact heading of its entry in `docs/INVARIANTS.md` (full text and the tests that pin it live there).
- P1 — The engine is a binary, never source.
- P2 — An agent sees only what the engine gives its seat.
- P3 — A game is reproducible from its inputs, on every operating system.
- P4 — Every game is replayed from its log and must match.
- P5 — An illegal answer is the agent's bug, recorded and never hidden.
- P6 — Records are data: byte-stable, versioned, and free of timings.
- P7 — No packages and no network without a ruling.

## Commands
```bash
dotnet run --project src/MtgPlay.Tests -c Release -- --only "<text>"   # tests whose name contains the text
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 20 --seed 0 --out out/records.jsonl   # short random run
dotnet run --project src/MtgPlay.Ui -c Release            # the human seat: serves a page on 127.0.0.1 only
python3 tools/docs-lint.py                              # run it yourself before pushing a Start or Reference edit
```
Run the tests for what you changed and a short random run; CI is the full gate. Show only `tail -n 5` plus `grep -E "FAIL|SKIP|RESULT"` of any build or test run. Never paste a full log.

## In every slice
- **One slice per change set, then stop for external review.** Work on a branch from `origin/main`, push it, open a pull request against `main`. Never push to `main`, never merge your own pull request, never force-push or rewrite pushed history.
- **Written walkthrough before code** for anything a ruling marks as design. Write it, stop, wait for go-ahead.
- **Model:** every ruling names its builder model at the top. Opus only for engine work on replacement, layers, copy, pause/resume, decision types or the DSL schema; Sonnet for everything else. If your session runs on another model than the ruling names, say so in your first reply.
- Never edit `engine/` or `decks/`. Never read or edit the engine or compiler repos. Never write to `mtg-reviewer`.
- Run the code before claiming it works. Report bugs found in your own work; don't fold them in silently.

## Read when needed
- `docs/WORKFLOW.md` — **read before your first commit**: pull request, report, `HANDOFF.md`, rulings, re-pins, versions, skills.
- `docs/INVARIANTS.md` — full text of P1–P7 and their tests.
- `rulings/`, `reports/`, `docs/archive/` — history; read only the one something names.
