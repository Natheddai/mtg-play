# Play verdict — PR 4 (`21013f7`, code `e8f3e29`, play 0.1.4): move to .NET 10 LTS: **approved**

Date: 2026-12-05 · No ruling was sent for this slice: it carries out the user's decision (2026-12-05) to leave .NET 8 (end of life) for .NET 10 LTS, not 11. Roadmap: housekeeping beside milestone 2/4 (the Windows page must keep running, ROADMAP milestone 4).

**In plain terms:** every Play project now builds for .NET 10, CI tests it on Windows and Linux and it is green, and the games it plays are byte-for-byte the same as before. To run the Windows page you now install "ASP.NET Core Runtime 10.0" (x64) instead of the .NET 8 one; the copy in the project's "Click here" folder is still the old .NET 8 build until it is replaced from the new CI artifact after merge.

**History rewrite (found 2026-12-10):** mtg-play's history was rewritten after this review began, so every SHA changed with identical trees: reviewed `44e7eb0` = now `21013f7` (head), `fe430f5` = `e8f3e29`, PR 3 head `2967392` = `d5b2163` (`git rev-parse <old>^{tree} <new>^{tree}` equal for each pair). CI re-ran on `21013f7`: `build-test-run` Windows and Linux, `cross-os`, `docs-lint` all success (12 of 12 check-runs). The evidence below names the original SHAs.

## Verdict on mtg-play PR 4 (base `claude/project-thread-fb1mrn` = PR 3 head `2967392`)
Commits: `fe430f5` the move (parent `2967392`, so cleanly stacked on PR 3), `44e7eb0` report + `HANDOFF.md`.
- **Diff (read in full, 11 files):** `Directory.Build.props` `net10.0` (LangVersion 12, deterministic, warnings-as-errors unchanged); `setup-dotnet` `10.0.x` in `ci.yml`, `long-run.yml`, `mixed-run.yml`; Windows `START.txt` text and README name "ASP.NET Core Runtime 10.0" with the `dotnet/10.0` download page; `CLAUDE.md`, `docs/INVARIANTS.md` P7 and the Ui csproj comment say ".NET SDK" with no number (Start/Reference carry no state: right); `AgentRegistry.Current` 0.1.3 → 0.1.4. `git grep` for `net8`/`8.0`/`.NET 8` at the head, outside `reports/`, `rulings/`, `engine/`, `decks/`: only two history lines in `HANDOFF.md`. No `global.json` or checked-in runtimeconfig pins an old version.
- **P1:** the vendored engine `engine/0.3.32/MtgEngine.dll` (net8.0) is untouched and loads on the .NET 10 runtime (the suite and the cross-OS game runs exercise it). **P7:** no package added.
- **CI on head `44e7eb0`:** push run 47549965294 and pull-request run 47549980602: `build-test-run (windows-latest)`, `build-test-run (ubuntu-latest)`, `cross-os` and `docs-lint` all **success** on both (8 of 8). Artifacts `mtg-play-ui-windows`, `run-Windows`, `run-Linux` produced. `cross-os` green means the Windows and Linux game records still match (P3).
- **Records:** builder reports golden record files byte-identical locally (suite 35/35, SDK 10.0.115); CI's golden checks agree. I did not run the suite locally (CI is the evidence).
- **Not verified:** the contents of the Windows artifact (artifact downloads are blocked from the containers), so "the page starts on a Windows PC with only the 10.0 runtime installed" rests on the user's try.

**Findings:** none in the code. Reviewer-side: `rulings/play/CLAUDE.start.md` still said ".NET 8"; fixed in this reviewer PR to match the PR's `CLAUDE.md` (now identical).

**After merge (order):** merge PR 3, retarget PR 4 to `main` (CI runs again; must stay green), merge PR 4. Then replace the project's `click-here/Browser screen/` copy with the `mtg-play-ui-windows` artifact of `main`, and the user installs ASP.NET Core Runtime 10.0 (x64). The builder commits this file verbatim with its next slice.
