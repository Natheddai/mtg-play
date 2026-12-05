# Play ruling — slice 3 review: approved (play 0.1.2)

Date: 2026-12-05 · **Builder model: none** (a record, not a slice). Roadmap: **milestone 2** (bot v1 + headless runner): its prerequisites are done. Commit this file verbatim as the first commit of the next Play slice (bot v1, ruled separately); until then there is nothing to build.

**In plain terms:** slice 3 does what was ruled. Every bot now sees only its own seat through the engine's seat handle, random-1 plays exactly as before, and the new random-2 wins 80% of games against three random-1 players, so it is a fair yardstick for bot v1. The builder also found and fixed a bug from slice 1: the winner was never written into records. Two things the engine doesn't tell a player yet (which abilities are mana abilities, how many targets a spell needs) go to the engine as asks. Approved by the user on 2026-12-05. Nothing is needed from the user.

## Evidence checked
- Heads: code `7231f95`, docs `46fa117`. Check-runs on `46fa117`: `docs-lint`, `build-test-run` (ubuntu, windows), `cross-os` success. On `7231f95`: the same, plus `long-run` 47468030512 (both OSes and `cross-os` success) and `mixed-run` 47468033503 (four rotations and `win-rates` success).
- `engine/0.3.32/`: `MtgEngine.dll`, `PLAYER_API.md`, `SHA256SUMS`, `SOURCE.txt` byte-identical to `relay/engine-player-0.3.32/`. `engine/0.3.31/` removed.
- Read: `Random2Agent.cs`, `RandomAgent.cs` (now `RandomTable` + random-1 + `SeatReads`), `Agents.cs`, the sums test, `HANDOFF.md`, the report.
- random-2 follows the ruling: mana abilities only through a plan, plan steps then the action with no draws between, plan dropped outside its priority window. Activating mana abilities while holding priority and then casting is legal (CR 605.3a), and mana abilities don't use the stack (605.3b), so the same seat gets priority back in the same step for the next step of the plan. The pool empties between steps (500.4), which is why the plan is dropped when the window changes.

## Findings ruled
1. **No mana-ability flag (O-8): approved as shipped.** random-2 takes an `ActivateAbility` only when it needs a plan. That costs a few free non-mana activations (fetch lands, Commander's Sphere's sacrifice) and is declared. Sent to the engine as an additive player-surface ask: mark mana abilities (CR 605.1a) on `AvailableAction`. With it, random-2 `1.1.0` takes those activations back.
2. **`winner` fix: approved.** `winner` comes from `Status.Winner`; the keys are unchanged, so `play-record/2` stands, and `docs/RECORD.md` notes that records before play 0.1.2 carry `winner: null`. Slice 1 and 2 win figures came from `endedBy` and stand. (The reviewer missed this in two reviews; from now on a review checks that every record field takes more than one value across a run.)
3. **No target count (O-9): approved, random-1 stays `1.0.1` (user, 2026-12-05).** While any permanent has a ward cost, every cast is left out, not only targeted ones (ward, CR 702.21, triggers only on becoming a target). No pinned deck has ward, so no game can differ. Bump random-1 to `1.0.2` in whichever slice first pins a deck with ward or takes a target count from the engine, and narrow the guard to targeted casts then. `ChooseCopyTargets` counting the copied spell's targets on the stack: approved (a copy has the same number of targets as its original, CR 707.10: a copy copies the decisions made for the spell, targets included).
4. Non-surface names the runner uses (`EngineVersion.Current`, `GameSerialization.LogToJson`, the `GameEvent` records): approved, runner side only, as ruled.
5. The random-1 fixture regenerated locally from `a022ba4`: approved, its hash equals slice 2's CI artifact.

## Baselines for the bot v1 ruling
- random-1 ×4 at 60 turns per player: 90% won, 98% past 25 turns (slice 2).
- random-2 ×4, 1,000 games: all won, median 28, p95 42, 681 past 25; no cap fired; 0.36–0.38 games/s.
- One random-2 vs three random-1, seats rotated, 1,000 games: random-2 80.0% (by seat: dain 87.2, frodo 82.4, slow_samurai 92.8, vrondiss 57.6), random-1 6.5% per seat, 5 turn-capped.
