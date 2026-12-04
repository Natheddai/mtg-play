# play-record/1

One JSON object per game, one per line of `records.jsonl`, in game-seed order. Keys appear in exactly this order.
Integers only; `null` where noted. Written by `src/MtgPlay/Runner.cs` (`Record.Write`).

| Key | Value |
|---|---|
| `schema` | `"play-record/1"` |
| `engine` | the engine's `EngineVersion.Current` (equals the vendored `engine/<version>/` folder) |
| `decks` | object: deck name → SHA-256 (hex) of that deck file, for each distinct deck seated, sorted by name |
| `seed` | the game seed (`--seed` + game index) |
| `engineSeed` | the seed given to the engine: `7000000 + seed` |
| `caps` | object: `turns`, `steps`, `events` (the caps the game ran under) |
| `endedBy` | `won` · `turnCap` · `stepCap` · `logCap` · `noDecision` · `agentError` |
| `winner` | the winning seat from the log's `GameEndedEvent`, or `null` |
| `agentError` | `null`, or object `seat`, `reason` (the first rejection reason, or the unknown request kind) |
| `turns` | the highest turn number started (`TurnStartedEvent`) |
| `steps` | decisions accepted by the engine |
| `events` | length of the game log |
| `logDigest` | SHA-256 (hex) of `GameSerialization.LogToJson(log)` with `\r\n` normalised to `\n` (the engine writes indented JSON with the OS line ending) |
| `replayOk` | P4: the state rebuilt from the log equals the final state |
| `seats` | array, one object per seat, below |

Per seat, in this order:

| Key | Value (counted from the log, never from the agent) |
|---|---|
| `seat` | index |
| `deck` | deck name |
| `agent`, `agentVersion` | the agent's name and version |
| `profile` | the agent's named weight profile; `null` for random-1 |
| `finalLife` | life of the state rebuilt from the log (damage changes life without a `LifeChangedEvent`) |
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

`summary.json` (schema `play-summary/1`) is not a record: it holds the run's `endedBy` counts, `cappedGames`,
replay failures, agent errors, rejections per agent, the records file's SHA-256, and timings (`wallSeconds`,
`gamesPerSecond`, `parallel`, `processorCount`, `gamesPerSecondPerThread`).
