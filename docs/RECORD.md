# play-record/2

One JSON object per game, one per line of `records.jsonl`, in game-seed order. Keys appear in exactly this order.
Integers only; `null` where noted. Written by `src/MtgPlay/Runner.cs` (`Record.Write`).

| Key | Value |
|---|---|
| `schema` | `"play-record/2"` |
| `engine` | the engine's `EngineVersion.Current` (equals the vendored `engine/<version>/` folder) |
| `decks` | object: deck name → SHA-256 (hex) of that deck file, for each distinct deck seated, sorted by name |
| `seed` | the game seed (`--seed` + game index) |
| `engineSeed` | the seed given to the engine: `7000000 + seed` |
| `caps` | object: `turnsPerSeat` (the per-player turn cap), `engineTurns` (the engine-turn limit it came to: `turnsPerSeat` x seats), `steps`, `events` (the caps the game ran under; defaults 10,000 steps and 20,000 events per 60 engine turns) |
| `endedBy` | `won` · `turnCap` · `stepCap` · `logCap` · `noDecision` · `agentError` |
| `winner` | the winning seat, from the engine's `Status.Winner`; `null` unless `endedBy` is `won` (play 0.1.0-0.1.1 wrote `null` always: they read a `GameEndedEvent` the engine does not log) |
| `agentError` | `null`, or object `seat`, `reason` (the first rejection reason, or the unknown request kind) |
| `turns` | the highest turn number started (`TurnStartedEvent`); the engine counts every player's turn, so turns per player is this divided by the seats, rounded up |
| `steps` | decisions accepted by the engine |
| `events` | length of the game log |
| `logDigest` | SHA-256 (hex) of `GameSerialization.LogToJson(log)` with `\r\n` normalised to `\n` (since engine 0.3.32 the text always uses `\n`; the normalisation is kept as a guard) |
| `replayOk` | P4: `GameEngine.VerifyReplay().Equal` (the state rebuilt from the log equals the final state) |
| `seats` | array, one object per seat, below |

Per seat, in this order:

| Key | Value (counted from the log, never from the agent) |
|---|---|
| `seat` | index |
| `deck` | deck name |
| `agent`, `agentVersion` | the agent's name and version |
| `profile` | the agent's named weight profile: bot-v1 writes the profile file's `id` (`name@version`, e.g. `default@1.0.0`; its bytes are pinned by a test, so a changed table needs a new version); `null` for random-1 and random-2; bot-hard writes bot-v1's, which it plays with |
| `tries` | bot-hard only: the lines it plays ahead for one decision (fewer on boards past 30 permanents) |
| `finalLife` | the seat's life in the engine's final state, from the public part of a view (`SeatView.Life`); equal to the rebuilt state's whenever `replayOk` |
| `eliminated` | a `PlayerLostEvent` or `PlayerLeftEvent` for the seat |
| `eliminatedOnTurn` | turn number of the latest `TurnStartedEvent` before that event, or `null` |
| `commanderCast` | `SpellCastEvent`s by the seat of its commander's definition |
| `commanderDied` | the seat's own commander (not a token or copy) moving battlefield → graveyard |
| `spellsCast` | `SpellCastEvent`s by the seat |
| `attackersDeclared` | attackers in the seat's `AttackersDeclaredEvent`s |
| `combatDamageToPlayers` | combat `DamageDealtEvent` amounts to players, by the source's controller |
| `rejections` | engine-rejected answers (P5) |

A turn-capped game is a draw counted in no seat's wins (user decision, `notes/bot-v1-decisions.md` in mtg-reviewer);
the record keeps `endedBy` and the raw facts and carries no score or rating.

`summary.json` (schema `play-summary/4`) is not a record: it holds the run's `endedBy` counts, `cappedGames`,
`maxTurnsPerSeat`, game length in turns per player (`gameLengthTurnsPerPlayer`: `median` and `p95` by nearest rank over all games, `slowLine` 25 and `gamesPastSlowLine`), replay failures, agent errors, rejections per agent, refused targets retried (`targetRetries`) and backed out of (`cancels`) per agent, the records file's SHA-256, and timings (`wallSeconds`,
`gamesPerSecond`, `parallel`, `processorCount`, `gamesPerSecondPerThread`). `play-summary/4` adds `firstSeed`, `wins` (per agent, and per agent and deck: `seats`, `wins`, `rate`, and the
95% Wilson range `wilsonLow`, `wilsonHigh`; a capped game is a non-win) and `previews` (bot v1's combat preview calls: `games`,
`total`, `maxPerGame`, `meanPerGame`, `combatDecisions`, `unknown`, and `flags` counted by kind).

`join` writes `play-join/1`: `games`, `shards`, `endedBy`, `replayFailures`, the joined records' SHA-256, `wins` and
`previews` as above, and `shardWallSecondsSummed`. The joined `records.jsonl` is the shards' lines in seed order, byte
for byte what one unsplit run with the same options writes.

## Changes
- play 0.2.1: `summary.json` is `play-summary/4` (`firstSeed`, `wins`, `previews`); new `play-join/1` from `join`. Records are unchanged (`play-record/2`).
- play 0.1.12: `summary.json` is `play-summary/3`, adding `targetRetries` and `cancels` per agent after `rejections` (P5's refused-target follow-up). Records are unchanged (`play-record/2`); a game's log can now hold `cancel` answers.
- play 0.1.2 (same `play-record/2` keys): `winner` now comes from `Status.Winner` (it was always `null`); `finalLife` from the engine's view instead of the rebuilt state; default `caps.steps` 10,000 per 60 engine turns (was 4,000).
- `play-record/2`: `caps` is `turnsPerSeat`, `engineTurns`, `steps`, `events` (was `turns`, `steps`, `events`). The turn cap is per player, and `steps` and `events` default to 4000 and 20000 scaled by `engineTurns` / 60. No other key changed.
