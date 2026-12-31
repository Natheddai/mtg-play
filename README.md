# mtg-play

Headless Commander game runner and bots for the MTG Everything project, playing on the vendored rules engine
(`engine/<version>/MtgEngine.dll`). Start with `CLAUDE.md`; current state is in `HANDOFF.md`; the record format is
`docs/RECORD.md`.

```bash
dotnet run --project src/MtgPlay.Tests                       # the suite
dotnet run --project src/MtgPlay.Cli -c Release -- run --games 100 --seed 0 --out out/records.jsonl --summary out/summary.json
dotnet run --project src/MtgPlay.Ui -c Release                 # play seat 0 yourself in the browser (127.0.0.1:5170 only)
```

On Windows: download the `mtg-play-<version>-windows` artifact of a green `verify-windows` run, unzip it, and double-click `MtgPlay.Ui.exe`
(see its `READ ME.txt`). Nothing needs installing. No terminal window opens; the page
opens in its own window (Microsoft Edge's app mode, else your default browser). The page's Quit button stops the
program; if only the window is closed, it stops by itself a few minutes later. Double-clicking again while it runs
opens the running game, and if a different version is running it offers to close that one first. Finished games are appended to
`out/human-games.jsonl` (play-record/2, agent `human`). **Report a bug** saves the seed, the game log in plain words
and your answers to the `bug-reports` folder beside the program.

To play a bug report again, from a clone at the version the report names (another version is refused and told which):

```bash
dotnet run --project src/MtgPlay.Ui -c Release -- --replay <report.txt> [--write <file>]
```

It uses the report's seed, decks and answers, then shows (or writes) the report as it reads at that point.
