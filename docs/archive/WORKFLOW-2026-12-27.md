# How work is done here (read before your first commit)

The rest of the rules are in `CLAUDE.md`.

## Pull request and review
- Work runs as threads in one claude.ai project: its coordinator starts your thread with a ruling and starts a separate review thread when you open a pull request. The reviewer reads GitHub only: pull requests, commits, CI check-runs, `reports/`. The user relays nothing: ask them only Magic or direction questions.
- The reviewer reviews the pull request's head, and the review thread merges it (a merge commit) once its verdict approves and CI is green on the head; the user decides direction and Magic rules, not merges. Fixes asked in review go on the same branch.
- The last commit of a slice adds its report and replaces `HANDOFF.md`. After a slice tell the user: `PR <link>, CI green on Windows and Linux at <SHA>, report in reports/`.

## One record per slice
- `reports/<date>-<head>.md`, short; it starts with `git log -3 --oneline` and `git status --short`, then: result (with a link to the ruling at its commit), deviations, findings, skips. Evidence lines (gates, CI links, numbers) are never cut.
- `HANDOFF.md` holds only what the next builder needs; never repeat the report. It keeps the byte budgets written in its own headings (at most 10000 bytes in all). What doesn't fit moves whole to `docs/archive/handoff-archive.md` with a one-line pointer, never deleted; a trim is its own commit with no decisions in it. CI (`tools/state-budget/`, vendored from the relay) fails when the file or a section is over budget, an `O-n` vanishes without staying in the file or the archive, or the archive loses a line.

## Rulings, engine and decks
- Rulings live in `Natheddai/mtg-reviewer` under `rulings/play/`. When your thread is started with a ruling ("new ruling `<file>`"), read it there from `main`. Don't copy it into this repo: the report links to it at its commit. `rulings/` holds the older copies.
- The engine and the compiler's decks reach you only through `relay/` in `Natheddai/mtg-reviewer`, when a ruling names a folder: copy the files byte-for-byte into `engine/<version>/` or `decks/`, with the relay's `SHA256SUMS` and `SOURCE.txt`, and check the sums in a test. If the engine is missing something or wrong, say so in the report for the user to relay.
- **Re-pins** come only through a ruling: when Play needs the new engine now or the user asks for a build to play, otherwise at most once per two card batches, riding along with a feature slice.

## Versions, agents, skills
- Commit messages: `play <version>: <change>`. The version is whatever `HANDOFF.md` says.
- Every agent has a name and a version string that goes into every record it plays. Change an agent's behaviour → bump its version.
- Skills: load only these plugin skills, each when it applies, and no others by default (each costs credit): `superpowers:systematic-debugging` when a test fails or something behaves unexpectedly; `superpowers:verification-before-completion` before calling a slice done or opening a pull request.
