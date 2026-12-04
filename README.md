# mtg-play

Headless Commander game runner and bots for the MTG Everything project, playing on the vendored rules engine
(`engine/<version>/MtgEngine.dll`). Start with `CLAUDE.md`; current state is in `HANDOFF.md`; the record format is
`docs/RECORD.md`.

```bash
dotnet run --project src/MtgPlay.Tests                       # the suite
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 100 --seed 0 --out out/records.jsonl --summary out/summary.json
```
