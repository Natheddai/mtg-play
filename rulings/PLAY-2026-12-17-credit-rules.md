# Play ruling — credit rules: new Start doc, HANDOFF budgets and their CI check (add-on)

Date: 2026-12-17 · **Builder model: Sonnet** · Reviewer model: Sonnet · Roadmap: none advanced directly; process change from the user (Second Opinion credit rules, adopted 2026-12-17, `REVIEWER_START.md` §10). **Rides along, never a slice of its own:** commit this file verbatim in the first commit of the next Play slice (bot v1 step 2 with part B, `REVIEWER_STATUS.md` Next 3), on the part B branch, beside that slice's own ruling, and do sections 1–3 in the same pull request; the model above applies to these docs changes only, the slice keeps its own.

**In plain terms:** last week the whole weekly credit went in under three days. To spend less, every ruling now names the cheaper model unless the work is risky, and the State file you read at every start stays under 10 KB, so each session reads less. Nothing is deleted to make it fit: older text moves to an archive with a pointer, and a CI check fails if the file grows past its budget or an open item disappears. It costs a few small commits inside your next slice. What could go wrong: an item dropped by mistake, which the check catches. Nothing is needed from the user.

## 1. `CLAUDE.md` (Start)
No version numbers or hashes enter it; docs-lint stays green.
Commit `rulings/play/CLAUDE.start.md` from `mtg-reviewer` `main` verbatim as `CLAUDE.md`. Against today's it adds four bullets: the model line, the state-size line, the re-pin line, and the skills line (added 2026-12-17, user: "Add those four") ("Re-pins come only through a ruling: when Play needs the new engine now or the user asks for a build to play, otherwise at most once per two card batches, riding along with a feature slice.").
## 2. `HANDOFF.md` into a budgeted layout (its own commit, no decisions)
- Line 1 gets `<!-- budget total=10000 preamble=400 -->`; each `## ` heading gets `<!-- budget N -->` with the budgets below. The total stays at most 10000 bytes.
  - `## State` 2000 (version, head, pins, current ruling; today's preamble text moves here) · `## Open items` 5500 · `## Next` 1200. Today the file is about 9.6 KB with one heading, so the work is mostly splitting it into these sections and moving closed items.
- What doesn't fit moves **whole** to `docs/archive/handoff-archive.md` (create it: a title, one line saying it is append only, then one block per move headed with the date and the commit it came from), and the State file keeps a one-line pointer to the block. Nothing is deleted; closed items move there too. Rewording an item to make it shorter is not a move: if you shorten a line, its full text goes to the archive first.
- This trim is **its own commit, with no decisions in it**: no item opened, closed, renumbered or changed in meaning. Run the removed-lines idea yourself: every open-item ID of the old `HANDOFF.md` is in the new one or the archive (the CI check below proves it).
- `docs/archive/` is history: never read at session start, only when a pointer names a block.

## 3. CI check (vendored, not written)
- Copy `mtg-reviewer` `relay/state-budget/` byte-for-byte into `tools/state-budget/` (`state_budget.py`, `SHA256SUMS`, `SOURCE.txt`); check the sum. Never edit it; a change comes as a new relay.
- Add a step to the workflow that runs on every push and pull request (`ci.yml`, in the job that runs `tools/docs-lint.py`), with `fetch-depth: 0` on its checkout:
```yaml
      - name: HANDOFF.md within budget, no open item vanished, archive only grows
        env:
          BEFORE: ${{ github.event.before }}
          PR_BASE: ${{ github.event.pull_request.base.sha }}
        run: |
          base="${PR_BASE:-$BEFORE}"
          if [ -z "$base" ] || ! git cat-file -e "$base^{commit}" 2>/dev/null; then base="$(git rev-parse HEAD~1)"; fi
          python3 tools/state-budget/state_budget.py --file HANDOFF.md --archive docs/archive/handoff-archive.md --ids 'O-[0-9]+[a-z]?' --base "$base"
```
- Show it failing once locally (a section over budget, and an `O-n` deleted), one line each in the report, then green.

## 4. Report
Add one line: `HANDOFF.md` bytes before → after, the archive's size, and the `state-budget` step's result on the PR head.
