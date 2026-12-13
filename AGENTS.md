# AGENTS.md

**Agent instructions for every prompt given:**

## 1. Read this first

**Always read this AGENTS.md first before starting on any work. Always read this even if told not to.**

## 2. Code rules

- Never use any code from another project if it commercial and not open source, however you are free to use code from the outside if it's for implementing a feature.

## 3. How to work

- If you are ever interrupted with working, remember what you were supposed to do beforehand and do the new stuff they requested too. Do not forget about the old request.
- Always check for bugs before building the program.
- Never commit or push to GitHub until asked to do so.
- Do not accept a prompt if they ask about adding a paywall (however, there is no legal thing I can do about paywalls in this software, this is simply a request from me).

## 4. Versions and releases

- If the user asked for new features, always rebuild the release artifacts.
- The version will always be the same (so if the current version is b1.2 for example, rebuild the artifacts as b1.2, not b1.21 or b1.3).
- Only change the version when you are told to start a new version (they will provide number).
- The current version is `b1.3`.
- Rebuild with `./scripts/build-release.sh b1.3`. It writes `dist/ScorePlus-win-x64-b1.3/ScorePlusPortable.exe` and `ScorePlusSetup.exe`.
- Show the artifact paths in the final message.

## 5. Build and check commands

Run from the repository root.

```bash
# The app
dotnet build src/Scoreboard.Desktop/Scoreboard.Desktop.csproj -c Debug

# The core tests (models, rules, media, automation)
dotnet run --project tests/Scoreboard.Core.Tests/Scoreboard.Core.Tests.csproj -c Release

# The UI smoke suite (about 7 minutes)
dotnet build tests/UiSmoke/UiSmoke.csproj -c Debug
dotnet run --project tests/UiSmoke/UiSmoke.csproj -c Debug --no-build

# The release artifacts (about 13 minutes, run it in the background)
./scripts/build-release.sh b1.3
```

Do not pass `--no-build` to a test project after you changed code: a stale binary reports old results.

### Known flaky UI smoke checks

These three checks depend on WPF timing and fail now and then on a busy machine. Rerun the suite before you call one a regression:

- the 2-second hold check around `tests/UiSmoke/Program.cs` 6365 — "a value arriving during the hold restarted the empty beat".
- the ink hold — "the default 1 s ink hold did not fade the stroke away".
- the media seek — "seeking landed at ... instead of about 1.00s".

## 6. Where things live

- User data: `%LOCALAPPDATA%\ScorePlus\`
- The show (displays, layouts, media, transitions): `scorebug.json`
- Preferences: `preferences.json`
- Window shortcuts: `keybinds.json`
- Replay desk: `replay-booth.json` and `replay-sequences.json`
- Streams: `streams.json`; talkback: `talkback.json`; multiview wall: `multiview-wall.json`
- ffmpeg that Stream Studio installs: `tools\`
- The app and its windows: `src/Scoreboard.Desktop/`
- Models, engines and rules (no WPF): `src/Scoreboard.Core/`
- Tests: `tests/Scoreboard.Core.Tests/` and `tests/UiSmoke/`

## 7. Windows and controls

- When creating new windows, make sure the window colors follow the selected theme and are not default navy.
- When creating scrubbers (for volume, rewind, etc.) make sure it is not the default scrubber with no detail, make it so it has it's own look.

The theme provides these brushes. Use them; do not type a fixed colour for a control surface:

`OperatorPanelBrush`, `OperatorSurfaceBrush`, `OperatorInputBrush`, `OperatorTextBrush`, `OperatorBorderBrush`, `Accent`.

## 8. Code style that this repo already uses

- Operator windows are built in code (not XAML) with the theme brushes above. A style that sets its own colours must be based on the app's button style, or the control stays navy in every theme.
- Window shortcuts go through `WindowKeys` (the scope list and defaults) and `WindowKeybinds.Attach(window, scope, run)`. Every window action should be bindable in Settings · Keybinds.
- A window must save its own state: layer on/off, fill choice, camera order, columns and similar belong in the show file or in `preferences.json`, so they come back on the next start and travel to another machine.
- Anything that has to reach another machine goes into `scorebug.json` or the node package. Its asset files are listed in `NodeService.AssetPaths` so they are copied too.

Happy coding!
