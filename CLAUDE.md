# MTG play — Start

C# / .NET headless game runner, bots, and a local browser interface for a human seat, that play Commander on a separate rules engine (`MtgEngine.dll`, a binary the reviewer relays to you; never source). This doc is **Start**: read every session, first, before anything else. It carries no state — no version numbers, no commit hashes, no open items — enforced by the `docs-lint` CI job (slice 1 builds it). If a line here would be wrong after the next slice, it belongs in `HANDOFF.md` (State). The full text of every hard rule below, with its tests, lives in `docs/INVARIANTS.md`.

## Connect-and-verify checklist
Run this at session start, and again after any resume, before reading anything past this doc:
1. **Attach and fetch:** `add_repo` `Natheddai/mtg-play` (push) and `Natheddai/mtg-reviewer` (read); `git fetch`. Refused → tell the user which repo, and to check the Claude GitHub App row in claude.ai's GitHub settings. Never work around it.
2. **State freshness:** run `git fetch --depth=50 origin main` first. The anchor is the last commit that touched `HANDOFF.md`: `git log -1 --format=%H origin/main -- HANDOFF.md`. Every commit after it must be docs-only (every file in `git diff --name-only <anchor>..origin/main` is a `*.md` file or under `reports/` or `rulings/`). If the anchor has no parent in the clone (`git rev-parse <anchor>^` fails), fetch deeper before you judge. Anything else → say State is stale.
3. **Push check:** a dry-run push to the branch you'll actually push to (your working branch, never `main`): `git push --dry-run origin HEAD:<branch>`.
4. **CI:** check-runs exist only on a push's **last** commit; earlier commits of a batched push show none (normal). On the latest SHA of `main`, and on the head of any open pull request of yours, every job of both operating systems (Windows and Linux) must have completed with success, the `docs-lint` job included. Valid results: success, "not run yet", or the failure; never a bare "ok". A green `docs-lint` is not CI evidence on its own.
5. **Fallback, only if step 1 or 3 fails:** the GitHub plugin tools (`mcp__github__*`). Plugin present but erroring = "failed"; absent = "unavailable". Writing through the plugin is a declared fallback only, with `push_files` as **one commit for the whole slice**. Afterwards fetch and confirm the remote head equals the commit the plugin returned, and `git diff <local commit> origin/main` is empty.
6. **First line of the first reply:** the evidence, not "ok": e.g. `access: anchor <sha> (last HANDOFF.md commit), N docs-only commits since, head <sha>, push dry-run ok to <branch>, CI success on <sha> (Windows + Linux, M jobs), plugin not needed`.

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
Slice 1 creates these; a missing one is a defect of slice 1.
```bash
dotnet run --project src/MtgPlay.Tests | tail -n 5     # the suite (a console runner; no test framework package)
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 100 --seed 0 --out out/records.jsonl   # the runner (see `--help`)
dotnet run --project src/MtgPlay.Ui -c Release            # the human seat: serves a page on 127.0.0.1 only and opens the browser (interface slice 1 creates it)
python3 tools/docs-lint.py                              # docs lint: run it yourself before pushing a Start or Reference edit
```
Redirect every build and test run to a file and show only `tail -n 5` plus `grep -E "FAIL|SKIP|RESULT"`. Never paste a full log into the conversation. CI is the evidence.

## Where everything else is
- `HANDOFF.md` — **State**: current version, head, current ruling, open items (`O-n`). Read every session, second. Replaced each slice, not appended.
- `docs/INVARIANTS.md` — **Reference**: full text of P1–P7 and their tests. Read on demand.
- `engine/<version>/` — the vendored engine binary and its hash list. Never edit; replace only by re-pinning from the relay.
- `decks/` — the vendored compiler deck files. Never edit; replace only by re-pinning from the relay.
- `rulings/` — every ruling this repo has received, committed verbatim. History; read only the one a task names.
- `reports/` — one file per finished slice (`<date>-<head>.md`). History; read only one you need.

## How work is done here
- **One slice per change set, then stop for external review.** Work runs as threads in one claude.ai project: its coordinator starts your thread with a ruling and starts a separate review thread when you open a pull request. The reviewer reads GitHub only: pull requests, commits, CI check-runs, `reports/`. The user relays nothing: ask them only Magic or direction questions.
- **Branch and pull request:** work on a branch from `origin/main` (the one your session is given), push it, and open a pull request against `main`. Never push to `main` and never merge your own pull request: the reviewer reviews the pull request's head, and the review thread merges it (a merge commit) once its verdict approves and CI is green on the head; the user decides direction and Magic rules, not merges. Fixes asked in review go on the same branch. Never force-push; never rewrite pushed history. The last commit of a slice adds its `reports/<date>-<head>.md` and replaces `HANDOFF.md`. After a slice tell the user: `PR <link>, CI green on Windows and Linux at <SHA>, report in reports/`.
- **Rulings** live in `Natheddai/mtg-reviewer` under `rulings/play/` (read-only for you; never write to that repo). When your thread is started with a ruling ("new ruling `<file>`"), attach that repo read-only, fetch the file from `main`, and commit it verbatim to `rulings/` here as the slice's first commit. The report starts with `git log -3 --oneline` and `git status --short`.
- **The engine and the compiler's decks** reach you only through `relay/` in `Natheddai/mtg-reviewer`, when a ruling names a folder: copy the files byte-for-byte into `engine/<version>/` or `decks/`, with the relay's `SHA256SUMS` and `SOURCE.txt`, and check the sums in a test. Never read or edit the engine or compiler repos. If the engine is missing something or wrong, say so in the report for the user to relay.
- **Written walkthrough before code** for anything a ruling marks as design (an agent's decision rules, the record schema when it changes, a new engine surface use). Write it, stop, wait for go-ahead.
- **Model:** every ruling names its builder model at the top. Opus only for engine work on replacement, layers, copy, pause/resume, decision types or the DSL schema; Sonnet for everything else. If your session runs on another model than the ruling names, say so in your first reply.
- **State size:** `HANDOFF.md` keeps the byte budgets written in its own headings (at most 10000 bytes in all). What doesn't fit moves whole to `docs/archive/handoff-archive.md` with a one-line pointer, never deleted; a trim is its own commit with no decisions in it. CI (`tools/state-budget/`, vendored from the relay) fails when the file or a section is over budget, an `O-n` vanishes without staying in the file or the archive, or the archive loses a line. `docs/archive/` is history: read a block only when a pointer names it.
- **Re-pins** come only through a ruling: when Play needs the new engine now or the user asks for a build to play, otherwise at most once per two card batches, riding along with a feature slice.
- **Skills:** load only these plugin skills, each when it applies, and no others by default (each costs credit): `superpowers:systematic-debugging` when a test fails or something behaves unexpectedly; `superpowers:verification-before-completion` before calling a slice done or opening a pull request.
- Run the code before claiming it works. Report bugs found in your own work; don't fold them in silently.
- Every agent has a name and a version string that goes into every record it plays. Change an agent's behaviour → bump its version.
- Commit messages: `play <version>: <change>`. The version is whatever `HANDOFF.md` says; never hard-code one in this file.
- Keep report narration short; evidence lines (gates, CI links, numbers) are never cut.
