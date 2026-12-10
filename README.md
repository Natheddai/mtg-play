# mtg-play

Headless Commander game runner and bots for the MTG Everything project, playing on the vendored rules engine
(`engine/<version>/MtgEngine.dll`). Start with `CLAUDE.md`; current state is in `HANDOFF.md`; the record format is
`docs/RECORD.md`.

```bash
dotnet run --project src/MtgPlay.Tests                       # the suite
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 100 --seed 0 --out out/records.jsonl --summary out/summary.json
dotnet run --project src/MtgPlay.Ui -c Release                 # play seat 0 yourself in the browser (127.0.0.1:5170 only)
```

On Windows without the SDK: download the `mtg-play-ui-windows` artifact of a green CI run, install Microsoft's ".NET 8
ASP.NET Core Runtime" (x64) once, and double-click `MtgPlay.Ui.exe` (see its `START.txt`). Finished games are appended
to `out/human-games.jsonl` (play-record/2, agent `human`).
