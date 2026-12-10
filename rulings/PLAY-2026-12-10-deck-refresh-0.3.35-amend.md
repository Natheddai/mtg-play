# Play ruling amendment — deck refresh 0.3.35: version 0.1.8, base on 0.1.7, copy the screen to the user's PC

Date: 2026-12-10 · **Builder model: Sonnet** (unchanged). Amends `PLAY-2026-12-10-deck-refresh-0.3.35.md`, which may already be committed on the builder's branch, so this is a new file rather than an edit.

**In plain terms:** a small "show the version" update (play 0.1.7) merged while the deck refresh was being built, so the deck refresh takes the next number, 0.1.8. Its rebuilt screen must also be copied onto your PC itself, not only into the project folder. Nothing is needed from you.

1. **Version 0.1.8**, not 0.1.7 (play 0.1.7 is `mtg-play` PR 8, merged as `f201109`: the page and the START window show the build). Agent bumps stay as ruled (random-1 1.0.3, random-2 1.0.2).
2. **Base:** merge `origin/main` (`f201109` or later) into your branch before your report commit (a merge, no rebase, no force-push); keep 0.1.7's `HANDOFF.md` lines you didn't change (O-18 included).
3. **Commits:** commit `PLAY-2026-12-10-build-version-review.md` and this amendment verbatim to `rulings/`, beside the files the main ruling names.
4. **The Windows screen (§4 of the main ruling), with O-18:** after updating `/mnt/project-files/click-here/Browser screen/`, also copy the same files to the user's PC folder `C:\Users\Nathe\Downloads\ai access\Click here\Browser screen` through folder access, with the game closed (ask the user to close it if a copy is refused because a file is in use), then read the files back and give their sizes and the sha256 of `MtgEngine.dll` and `MtgPlay.Ui.dll` in the report. Then the page and the START window must show "version 0.1.8 (engine 0.3.35)": say that the user can check it there.
