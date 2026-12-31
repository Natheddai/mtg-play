# MTG play (Start)

C# / .NET headless game runner, bots, and a local browser page for a human seat, playing Commander on a rules engine that
arrives as a binary (`MtgEngine.dll`). No versions, commits or open items here (`docs-lint`): those are in `HANDOFF.md`.

## Session start (and after a resume)
1. `add_repo` `Natheddai/mtg-play` (push) and `Natheddai/mtg-reviewer` (read). Refused → tell the user which repo, and
   to check the Claude GitHub App row in claude.ai's GitHub settings. Never work around it.
2. `tools/session-check.sh`; its one line opens your first reply. Read further only if it fails. CI runs on pull
   requests and `main` pushes only, so "not run yet" is a valid result, a bare "ok" is not.
3. Read `HANDOFF.md` and your ruling (`mtg-reviewer` `rulings/play/` on `main`).

## Hard rules
Each line is the exact heading of its entry in `docs/INVARIANTS.md` (full text and tests are there).
- P1 — The engine is a binary, never source.
- P2 — An agent sees only what the engine gives its seat.
- P3 — A game is reproducible from its inputs, on every operating system.
- P4 — Every game is replayed from its log and must match.
- P5 — An illegal answer is the agent's bug, recorded and never hidden.
- P6 — Records are data: byte-stable, versioned, and free of timings.
- P7 — No packages and no network without a ruling.

## Hard limits
- One slice per change set, then stop for external review: branch from `origin/main`, pull request against `main`.
  Never push to `main`, merge your own pull request, force-push or rewrite pushed history.
- Never edit `engine/` or `decks/` by hand. Never read the engine or compiler repos. Never write to `mtg-reviewer`.
- **Written walkthrough, then wait for go-ahead,** before code for anything a ruling marks as design.
- Engine and decks come only from `mtg-reviewer` `relay/`, when a ruling names a folder: copy byte-for-byte into
  `engine/<version>/` or `decks/` with its `SHA256SUMS` and `SOURCE.txt`, and check the sums in a test. An engine gap
  or bug goes in your report; the reviewer relays it.
- A change to an agent's behaviour bumps its version, which goes into every record it plays.
- The ruling names the builder model (Opus only for engine work: replacement, layers, copy, pause/resume, decision
  types, DSL schema); say if yours differs.
- The repo is public: no personal details.
- Skills: only `superpowers:systematic-debugging` and `superpowers:verification-before-completion`, when they apply.

## Working
```bash
dotnet run --project src/MtgPlay.Tests -c Release -- --only "<text>"   # tests whose name contains the text
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 20 --seed 0 --out out/records.jsonl   # short random run
dotnet run --project src/MtgPlay.Ui -c Release            # the human seat: serves a page on 127.0.0.1 only
python3 tools/docs-lint.py                              # before pushing a change to this file or INVARIANTS
```
- Run what you changed and the short random run; CI is the full gate. Show only the last lines and `FAIL|SKIP|RESULT`.
- Commit messages: `play <version>: <change>`, the version from `HANDOFF.md`.
- The last commit adds `reports/<date>-<head>.md` (opens with `git log -3 --oneline` and `git status --short`; result,
  ruling link at its commit, deviations, findings, skips; evidence lines are never cut) and replaces `HANDOFF.md`. Then
  tell the user: `PR <link>, CI green on Windows and Linux at <SHA>, report in reports/`. Ask the user only Magic or
  direction questions. Review fixes go on the same branch; the review thread merges.
- `HANDOFF.md` keeps its headings' byte budgets (CI `tools/state-budget/`); overflow moves whole to
  `docs/archive/handoff-archive.md`, never deleted.

## Read when needed
`docs/SCREEN.md` before any UI work (design principles and the screen spec). `docs/INVARIANTS.md` (rule text and tests). Not `rulings/`, `reports/`, `docs/archive/` unless something names a part.
