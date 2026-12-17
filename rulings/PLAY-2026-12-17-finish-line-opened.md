# Ruling PLAY-2026-12-17-finish-line-opened: finish line on PR open only; state-budget re-vendor

**Builder model: Sonnet. Reviewer model: Sonnet.** (START §10.1.) Not milestone 3: a follow-up from the user's milestone 2 audit (2026-12-17). Walkthrough: skip (CI and vendored tool only). Fresh branch from `origin/main`; no engine or deck re-pin.

## Goal
A reopened pull request can never re-run the judging seeds, and Play checks its state file with the fixed budget tool.

## Do
1. **`ci.yml`:** `finish-line-shard` and `finish-line` run only on `workflow_dispatch`, or on `pull_request` when `github.event.action == 'opened'`. Not on `reopened`, `synchronize` or any other action. Keep the `base_seed` input and the pull-request default of 5000.
2. **Re-vendor `relay/state-budget/`** (mtg-reviewer `main`) byte-for-byte into `tools/state-budget/`, with its `SHA256SUMS` and `SOURCE.txt`. The fixed tool counts an open-item ID only where it starts a line. Run it on `HANDOFF.md` and say in the report whether any `O-n` now fails; if one does, fix `HANDOFF.md` by moving the item to the archive, never by deleting it.
3. Copy this ruling verbatim to `rulings/` as the first commit. Play version: patch bump (bot v1 1.1.0 and profile default@1.1.0 unchanged). `HANDOFF.md` and a short report as usual.

## Expected when the PR opens
The finish line runs once more on seeds 5000–5999 with the unchanged bot v1.1. That run is a reproducibility check, not a new judgement: it must give exactly **784 of 1000** and the same per-deck counts as PR 15 (run 50126487825). Any other number is a determinism bug (P3): report it and stop. Long runs go unattended: check once when the run ends, no polling.

## Later rulings
Every ruling that changes the bot names its own fresh judging seed range and sets it as the pull-request default in this same change; seeds 5000–5999 are used up.

## Stop
At the open pull request. No Windows zip.
