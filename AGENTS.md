# AGENTS.md

**Agent instructions for every prompt given:**

## 1. Read this first

**Always read this AGENTS.md first before starting on any work. Always read this even if told not to.**

## 2. Code rules

- Never use any code from another project if it commercial and not open source, however you are free to use code from the outside if it's for implementing a feature.

## 3. How to work

- If you are ever interrupted with working, remember what you were supposed to do beforehand and do the new stuff they requested too. Do not forget about the old request.
- A big request (several separate areas, such as a desk, a studio panel and a macro step) goes to subagents: give each part its own agent, one owner per file, and read every report before you say the work is done. Do the shared files yourself (this file, `CHANGELOG.md`, the tests) so two agents never edit one file.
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

- the 2-second hold check — "a value arriving during the hold restarted the empty beat".
- the ink hold — "the default 1 s ink hold did not fade the stroke away".
- the media seek — "seeking landed at ... instead of about 1.00s".

## 6. Where things live

- User data: `%LOCALAPPDATA%\ScorePlus\`
- The show (displays, layouts, media, transitions): `scorebug.json`
- `.spg` is the whole game: `GameFileDocument` carries `Game`, `Design` (every display, layout, transition, video transition, pair rule, score timing, brand, storyboard and sponsor) and `Venue`. `.spl` is one layout; `.spd` is one display, including its broadcast raster and automation rules. Autosaves are `.spg` files with the design. The media library is per machine; a node receives referenced files in its content package, so a shared `.spg` needs the media copied or the node sync run.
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

### The drawing panel

- The operator draw window has no **Arrow** tool. The toolbar carries **Color** (not Colour) and the **Arrow end** toggle sits next to it. `Arrow end` stays on across brush changes, and while it is on every stroke with a direction (pen, highlighter, line) ends with the same head. A closed shape (box, ellipse, diamond, zone, spot) has no end, so it gets no head. `AnnotationToolMode.Arrow` is still handled when old ink is loaded.
- The panel has pen, highlighter, line, box, ellipse, diamond, zone, spot and eraser. `Zone` is a cone from the press point to the drag point: full colour at both ends, a tint of the same colour between them. `Spot` is a full-colour ring around a tinted middle.
- A filled tool cannot be an ink stroke, because a stroke is one colour along a line. The filled marks live on the shared layer under the ink in `AnnotationBoard`, so every audience window draws the same marks and they fade, clear and undo with the ink.

## 8. Code style that this repo already uses

- Operator windows are built in code (not XAML) with the theme brushes above. A style that sets its own colours must be based on the app's button style, or the control stays navy in every theme.
- Window shortcuts go through `WindowKeys` (the scope list and defaults) and `WindowKeybinds.Attach(window, scope, run)`. Every window action should be bindable in Settings · Keybinds.
- A window must save its own state: layer on/off, fill choice, camera order, columns and similar belong in the show file or in `preferences.json`, so they come back on the next start and travel to another machine.
- Anything that has to reach another machine goes into `scorebug.json` or the node package. Its asset files are listed in `NodeService.AssetPaths` so they are copied too. Sound cues count: `ScorebugLayout.SwitchSoundPath`, `LayoutState.SoundPath` and `ScorebugElement.LayerOffSoundPath` are listed there.

## 9. Display Studio: score motions, states and sounds

- The studio button is called **Layout Settings**, not Motions. It opens one window holding the layout transition, the score motions, the sounds and the state hand-overs. The bar is reparented, not copied, so its handlers keep working.
- A score motion is a layer motion. `ScorebugLayout.ScoreAnimationForAmount` answers one exact signed change; `ScorebugLayout.ScoreMotionFor` falls back to `DefaultScoreAnimation`. A value with no row of its own must play the default, never a plain print and never another value's clip. Each row also has `ScoreAnimationRule.Seconds`: null keeps the clip's authored length, a number overrides it, and `ScorebugCanvasView` passes it to `MotionClip.SpeedForScore` so +3 and +6 can run for different times.
- The paint must print a value that has a score motion with `ScorebugTransition.Cut` (see `ShowValue(..., plain)`), and the motion owns the changed layer until it ends (`_scoreAnimatedIds`). Do not let the layer's own transition run under it.
- A motion built for a whole frame needs scaling for a layer: pass `space` = `clamp(max(Height, Width*0.5)/64, 1, 6)` to `MotionPlayback.PlayPhase` and `HoldAt`.
- A state hand-over belongs to the pair: `ScorebugLayout.StateTransitions` (from state → to state) wins over the arriving state's `TransitionClip`. Several pairs may share one clip. `ActiveStateId` is the state on air, and only a real publish changes it — a studio preview must not.
- Each saved state owns its Transition, Seconds and TransitionClip. `ScorebugCatalog.UpdateLayoutState` updates only the artwork of a non-Main state and keeps its hand-over; the studio's `_stateTransitionEditing` guard stops an autosave while the Transition/Seconds/Clip controls are being edited, and Main is never autosaved that way.
- **Transition Manager** (`TransitionManagerWindow`, opened from the **Transition Manager…** button in the Transition Builder's Transition kind) lists every hand-over: layout pairs A → B (`ScorebugCatalog.LayoutTransitions`), state pairs A → B and the saved video transitions with their mark in, cut beat and chroma keys. The pair rule A → B (`LayoutTransitionRule`) is applied in `PublishLayout` and `PublishStoryboardScene` and wins over the arriving layout's own `Transition` strip; an empty pair falls through to the layout default. `NodeService` copies `LayoutTransitions` with the show.
- Display Studio's **Layout Conditionals** and **Layout Settings** buttons live on the LAYOUT card next to the layout strip, not on the DISPLAY card. The ready-made score motions in the rule picker carry stable ids (`MotionClip.ScoreAnimationPreset("Pop").Id == "score-preset-pop"`), so the picker finds the same clip after save and reload.
- Element logic `ElementLogicAction.Shake` shakes the element left and right (`ScorebugCanvasView.StartLogicShake`, labelled "Shake (while matched)") while its rule matches; clearing the rule calls `StopLogicShake`, which puts the element's own `RenderTransform` back. Pulse, Flash and Shake loop only while matched.
- A preview is not a take. In Live Switch a state chip and a layer chip only stage the change in the preview monitor; TAKE publishes it. A layer take goes through `PublishPartChange` so it leaves on the part motion.
- Sounds play through `CueSounds.Play(path)`: the layout going on air, a state being chosen or taken, and a layer switching off. A blank path, a missing file or a file the machine cannot decode does nothing.
- A score motion has an **Affects** target: the layer (or group) it moves. `ScoreAnimationRule.TargetId` and `DefaultScoreAnimationTargetId` hold it, `ScoreMotionTargetFor(amount)` answers the value's row first and then the default's target, and an empty target keeps the automatic behaviour (the score layer, or the whole frame). A targeted motion must leave every other layer still.
- A state pair can name its animation: the pair row in Layout Settings offers the state's own hand-over, the built-in presets, the Transition Builder clips and the saved animations. Choosing "State's own hand-over" removes the pair, so the arriving state's `TransitionClip` is used again.
- A layout's video hand-over is `TransitionVideoPath` plus its mark-in, cut beat and chroma keys. The saved ones live in the layout catalog's `VideoTransitions` and are managed in the **Video library…** window (`VideoTransitionWindow.Manage`): **New video transition…** to add one, **Use for this layout** to copy it onto a layout, **Edit…** to change it and **Delete** to remove it from every list. `TransitionVideoPath`, `LayoutTransitions[].VideoPath`, `PublishedMotion.VideoPath` and the library paths are in `NodeService.AssetPaths`, so they travel to a node.
- A pair or storyboard video is a **take** property, never a design edit. `ApplyLayoutPair` and `PublishStoryboardScene` write `LayoutMotion.VideoPath`/start/cut/keys into `PublishedMotion`; `ScorebugCanvasView.WithHandover` applies them to a copy. The layout's own `TransitionVideoPath` must survive, or a one-off pair would override every later plain take.

## 10. Replay, cameras and streams

- Replay Switch: one fill has **one start bar** (where the replay begins) and **one speed bar** (the rate). There is no second position bar. A take puts the fill on air on the frame it holds; ▶ is the only thing that starts it, and it always rolls from the start point. Do not add an automatic play to a take.
- CLEAR goes through `MediaSession.LeaveReplay`, which now calls `MediaPlayback.ClearOnAir`. Dropping the decoders alone left the replay cue on air and the audience on its last frame.
- `CameraFeed` captures at the device's own rate. `CameraSegment.Fps` is the rate the clip was written at; `Export` and the replay decoder use it. Never introduce a fixed capture rate: a slow replay then has only a few frames and looks choppy.
- A value crossing owns its own opacity while it runs. `ScorebugTextBlock.ApplyStyle` must not write `TextOpacity` while `_animating`, or the empty beat of `HoldSwap`/`HoldCut` ends on the next clock tick.
- `HoldSwap` and `HoldCut` hold for exactly `TransitionHoldSeconds`, whatever `TransitionSeconds` is. `ScorebugRender.UpdateText` handles them before the cut/snap guard and `TryPlayHoldSwap` uses the hold time for the blank beat (after the fade-out for `HoldSwap`, from the start for `HoldCut`). A repaint or a newer value during the beat goes through `_holdLandingText` and must not restart the beat.
- Timecode prints `HH:MM:SS:MS` (hours, minutes, seconds and two finer digits), `HH:MM:SS` or `HH:MM`, chosen by the element's `TimecodeFormat` (`null`/"Seconds"/"Minutes" in `TimecodeOptions`). The full form is time of day `HH:mm:ss:TT`, not a frame counter. A view with `{{TIMECODE}}` refreshes every 40 ms (`UsesTimecode()`); without it the wall clock ticks once a second.
- Stream Studio (`LiveBookWindow`) and Live Channel (`LiveChannelWindow`) render on the dispatcher. Keep their rates modest (30 and 20 a second). The picture follows the display's chosen raster up to 4K (`BroadcastStandards.FrameSize`), raised to the layout's own size when the artwork is larger; there is no 1080p cap. A 4K push uses a 24 Mbps x264 target and a 3840 px scale limit, a 1080p push keeps 6 Mbps. A stream surface needs `liveValues: true`, or it keeps the picture it was built with.
- `ScorebugCanvasView.LastScoreMotionName` names the score motion the view last played. The smoke suite uses it to prove a +2, a +3 and a default each play their own rule.
- Replay Switch and Talkback both have **pages**: a page strip under the header, up to 8 pages, `+` adds one and `−` removes the current one (an empty or missing page falls back to page 1). A page holds that desk's own state — the two fills for the replay desk, the three lines for talkback. A page change never takes anything to air and never stops a rolling replay or closes a held talkback line: the desk refuses the change and says why. The replay pages are saved in `replay-switch.json`, the talkback pages in `talkback.json` (`Pages` plus the current `Page`, with the old `Lines` field kept so an older build still opens).

## 11. Players, rosters and macros

- A player's details are Number, Name, Position, **Class** and Group. Class is free text (FR, SO, JR, SR or anything else), trimmed to 24 characters, saved in `rosters.json` and carried into `SelectedPlayer.Class`. It is part of `PlayerFields.Fixed`, so `{{PLAYER:HOME:Class}}` and the studio's player-field picker offer it, and it is part of `GameEngine.PlayerSignature`, so a class-only edit repaints the graphic. A roster import (`RosterFiles.Clean`) and the export/report keep it.
- `MacroActionKind.PlayerOnAir` puts a chosen player on air for one side. It goes through `GameEngine.SelectPlayer`, the same cue as a click in Rosters, so the name, number and stats print at once. An empty or unknown player does nothing.
- A live clip pauses on the frame it holds, on the fill, the preview and the audience. A pause must not wipe or restart the position, and it must reach the session when the session's current cue is that clip, or the cue's own roll flag when it is not.
- The Mark In scrubber in the video transition editor and in Live Clips is a designed control (`TransitionScrubberStyle`, `LiveClipScrubberStyle`): a rounded theme track, an accent fill to the mark and a round handle. Do not leave it as a default Slider.

## 12. Clocks, flags and custom timers

- The game clock shows Clock, Final or **Halftime** (`GameClockMessage.Halftime = 3`). The template prints `Halftime`, or `HALFTIME` when the element's all-caps setting (`downCaps`) is on. Radio buttons on the control panel offer all three, and macro steps clamp the value to 0..3.
- Every flag name is title case (`GameEngine.PenaltyTypes`, `PenaltyTypesBySport`). `GameEngine.TitleCasePenalty` lifts old sentence-case values and keeps small joining words lower ("Hit by Pitch", "Back of Stick", "Helmet-to-Helmet"). `SetPenalty` stores title case, `Load` title-cases older shows, and the control panel toggle reads **No Flag** / **Flag Down**.
- A custom timer can be made with `AddStat(..., overrun: true)`: `GameStat.ClockOverrun` lets it keep counting below zero down to -359999 (signed display `-MM:SS` via `ClockFormat.FormatSigned`, and `ClockFormat.TryParse` accepts a leading `-`). A timer without overrun still stops at 0:00. The Add Stat dialog has a **Keep counting past 0:00 (overrun)** checkbox for countdown timers.
- A custom timer can count down to a real-world time with `AddStat(..., targetSeconds: 16*3600+30*60)`: `GameStat.ClockTargetSeconds` stores seconds since midnight and `ClockTargetAt` stores the next occurrence. `ClockFormat.TryParseTimeOfDay` accepts `4:30 pm`, `4:22:05 pm`, `16:30` and `4 pm`; `ClockFormat.FormatTimeOfDay` prints it back. `Tick` follows the wall clock, stops at 0:00, and `ResetStatClock`/`ToggleStatClock` re-arm the next occurrence. Typing an exact time clears the target.
- Hardware owns the clock, score and period. `ApplyHardwareSnapshot` clears `ClockMessage` back to `Clock` whenever a controller frame carries live values, so a software Final or Halftime cannot survive a hardware update; `Tick` stays paused while `HardwareControlled`.

Happy coding!
