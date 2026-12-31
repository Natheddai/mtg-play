---
name: verify
description: Check the packaged Windows app by playing it - start it as a player would, play full games by clicking the page, try to break it. Use after a change to the page, the server or the publish step, after an engine re-pin, and before giving anyone a build.
---

# Verify the app

`tools/verify/play.mjs` drives the real page with real mouse and key events (no packages, only Node and Edge or
Chrome). It reports: page or console errors, server errors, buttons that cannot be clicked, a game that stops
moving, words like `null` or `[object` on the page, a failed replay check, a bad bug report, and a program that
does not start or stop.

## On real Windows (the proof)
GitHub's `windows-latest` runner, workflow `verify-windows`: it builds the self-contained zip, unpacks it into a folder
whose path has a space, hides the runner's .NET, starts the program from Explorer, then plays and breaks it.

- A pull request that touches the page, the server, the runner, the engine, the decks or the script runs it by itself.
- By hand: `gh api -X POST repos/Natheddai/mtg-play/actions/workflows/verify-windows.yml/dispatches -f ref=<branch> -f 'inputs[games]=4' -f 'inputs[seed]=0'`
- Three jobs run side by side: `play (games)` (the full games), `play (rest)` (starts, stops, breaks, quitting) and
  `versions` (`tools/verify/versions.mjs`: this build opened over 0.5.0 to 0.9.0, and the program after its window closes).
- Only when all three pass is the build uploaded as `mtg-play-<version>-windows`: that artifact is the one to hand out.
- Results: each job log ends `RESULT <n> fault(s)`, and each has an artifact `verify-windows-*` with `report.md` and
  screenshots. A run is clean when all are.
  Where artifact downloads are blocked, the job log has the whole report.

## Here (quick, while fixing)
```bash
dotnet publish src/MtgPlay.Ui -c Release -o out/local && cp -r decks out/local/decks
node tools/verify/play.mjs --app out/local/MtgPlay.Ui.dll --games 4        # --only games | breaks | stops | rest, --seed N, --headed
node tools/verify/screen.mjs --app out/local/MtgPlay.Ui.dll   # a made-up turn-40 table at 1920x1080: overlap, off screen, text size, contrast
xvfb-run -a node tools/verify/versions.mjs --app out/local/MtgPlay.Ui.dll --old <a released build's MtgPlay.Ui.dll>
```
A full game takes about 4 minutes, the break tries about 8.

## Reading the result
Before giving anyone a build, read `KNOWN_FAULTS` in `src/MtgPlay.Ui/wwwroot/app.js` ("Known problems" on the page):
remove what is fixed and add what this build has that a player would hit, in plain words.

Every fault is a finding: fix it, or report it with why not. Look at the screenshots too; the script cannot judge
whether a page looks right. Add a try to the script for each new kind of thing the page can do (a new question from
the engine gets clicked by the general rules, but check it was asked: the report lists the questions met).

## What it cannot check (list these for the user)
The SmartScreen "Windows protected your PC" warning and unzipping with Explorer on a downloaded file; a PC without
Edge; how it looks on the user's screen and scaling; whether the game is pleasant or makes sense to play.
