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

The theme provides these brushes. Use them; do not type a fixed color for a control surface:

`OperatorPanelBrush`, `OperatorSurfaceBrush`, `OperatorInputBrush`, `OperatorTextBrush`, `OperatorBorderBrush`, `Accent`.

### The drawing panel

- The **Telestrator Window** (the audience window while annotation tools are open) has no **Arrow** tool. The toolbar carries **Color** (American spelling) and the **Arrow end** toggle sits next to it. `Arrow end` stays on across brush changes, and while it is on every stroke with a direction (pen, highlighter, line) ends with the same head. A closed shape (box, ellipse, diamond, zone, spot) has no end, so it gets no head. `AnnotationToolMode.Arrow` is still handled when old ink is loaded.
- The panel has pen, highlighter, line, box, ellipse, diamond, zone, spot and eraser. `Zone` is a cone from the press point to the drag point: full color at both ends, a tint of the same color between them. `Spot` is a full-color ring around a tinted middle.
- A filled tool cannot be an ink stroke, because a stroke is one color along a line. The filled marks live on the shared layer under the ink in `AnnotationBoard`, so every audience window draws the same marks and they fade, clear and undo with the ink.

## 7b. Program preview and theme chrome

- The Program Preview rail has no separate output dropdown; the preview's display picker chooses the display and the audience monitor follows the published output. `MainWindow` has no scroll bar and no scrolling in the rail: the preview row takes the remaining height while Quick Media / Quick Layouts keep their full height above the pinned sound meter and audience monitor, so all quick layout buttons show without a scroll bar. The OUTPUT/AUDIENCE caption above the audience monitor is removed (the monitor keeps its own AUDIENCE VIEW header). Detached `GameControlWindow` keeps its scrolling upper section.
- `QuickMediaBar` and `QuickLayoutBar` resolve their palette from `ThemeManager.ChromeColors(theme)` and repaint through `ApplyTheme(theme)`; both `MainWindow` and `GameControlWindow` call it on a theme change, so the boxes match the selected theme instead of staying navy. `LauncherWindow` buttons (`LauncherButton`/`LoadButton`/`AutosaveButton`) use a custom template whose hover/press states soften the button's own fill instead of the stock pale-blue highlight.

## 8. Code style that this repo already uses

- Operator windows are built in code (not XAML) with the theme brushes above. A style that sets its own colors must be based on the app's button style, or the control stays navy in every theme.
- Window shortcuts go through `WindowKeys` (the scope list and defaults) and `WindowKeybinds.Attach(window, scope, run)`. Every window action should be bindable in Settings · Keybinds.
- A window must save its own state: layer on/off, fill choice, camera order, columns and similar belong in the show file or in `preferences.json`, so they come back on the next start and travel to another machine.
- Anything that has to reach another machine goes into `scorebug.json` or the node package. Its asset files are listed in `NodeService.AssetPaths` so they are copied too. Sound cues count: `ScorebugLayout.SwitchSoundPath`, `LayoutState.SoundPath` and `ScorebugElement.LayerOffSoundPath` are listed there.

## 9. Display Studio: score motions, states and sounds

- The studio button is called **Layout Settings**, not Motions. It opens one window holding the layout transition, the score motions, the sounds and the state hand-overs. The bar is reparented, not copied, so its handlers keep working.
- A score motion is a layer motion. `ScorebugLayout.ScoreAnimationForAmount` answers one exact signed change; `ScorebugLayout.ScoreMotionFor` falls back to `DefaultScoreAnimation`. A value with no row of its own must play the default, never a plain print and never another value's clip. Each row also has `ScoreAnimationRule.Seconds`: null keeps the clip's authored length, a number overrides it, and `ScorebugCanvasView` passes it to `MotionClip.SpeedForScore` so +3 and +6 can run for different times. `MotionPlayback` scales every key time by the same playback rate and sets each animation's `Duration` to the scaled phase length, so a longer or shorter rule stretches the whole motion and never stops at a track's authored last key.
- The paint must print a value that has a score motion with `ScorebugTransition.Cut` (see `ShowValue(..., plain)`), and the motion owns the changed layer until it ends (`_scoreAnimatedIds`). Do not let the layer's own transition run under it.
- A motion built for a whole frame needs scaling for a layer: pass `space` = `clamp(max(Height, Width*0.5)/64, 1, 6)` to `MotionPlayback.PlayPhase` and `HoldAt`.
- A state hand-over belongs to the pair: `ScorebugLayout.StateTransitions` (from state → to state) wins over the arriving state's `TransitionClip`. Several pairs may share one clip. `ActiveStateId` is the state on air, and only a real publish changes it — a studio preview must not.
- Each saved state owns its Transition, Seconds and TransitionClip. `ScorebugCatalog.UpdateLayoutState` updates only the artwork of a non-Main state and keeps its hand-over; the studio's `_stateTransitionEditing` guard stops an autosave while the Transition/Seconds/Clip controls are being edited, and Main is never autosaved that way.
- **Transition Manager** (`TransitionManagerWindow`, opened from the **Transition Manager…** button in the Transition Builder's Transition kind) lists every hand-over: layout pairs A → B (`ScorebugCatalog.LayoutTransitions`), state pairs A → B and the saved video transitions with their mark in, cut beat and chroma keys. The pair rule A → B (`LayoutTransitionRule`) is applied in `PublishLayout` and `PublishStoryboardScene` and wins over the arriving layout's own `Transition` strip; an empty pair falls through to the layout default. `NodeService` copies `LayoutTransitions` with the show.
- **Animation Manager** (`AnimationManagerWindow`, opened by the **Animation Manager** button in the Animation Maker) mirrors the Transition Manager for values: it saves score animations per layout and signed score change, lists each layout's default score motion, opens the built-in value templates (Shrink wheel, Spin, Flip, Spin flip and the rest) in the Animation Maker, manages the saved animation library with Edit/Delete, and makes **video animations** (`ScorebugDocument.VideoAnimations` / `ScorebugCatalog.VideoAnimations`, saved with `SaveVideoAnimation`, removed with `RemoveVideoAnimation`, found with `FindVideoAnimation`). Saved animations are offered in Display Studio **Behaviour · Value change** (labelled `Animation · name`), the Animation Maker library, and the Layout Settings score animation pickers. `MotionClip.ScoreAnimationPresets` includes `Shrink wheel`, `Spin`, `Flip` and `Spin flip`; `MotionClip.AnimationPresets` also includes the three named value styles.
- **Video animations and attachments.** A video animation uses the same `VideoTransition` shape as a saved video transition (clip, mark in, cut beat, chroma keys) and adds `Attachment` (`VideoAttachmentKind`: `FullFrame`, `Object`, `Tag`), `TargetLayoutId`, `TargetElementId` and `Tag`. `VideoTransitionWindow.CreateAnimation` opens the editor titled **Video animation** from the Animation Manager's **New video animation…** button; the same editor's **Attach to** picker offers **Whole frame**, **Specific object** (layout and object pickers) or **Tag**, and `TransitionManagerWindow` also has **New video animation…** and lists video animations with their attachment label in its transition choices. A pair rule copies the chosen video's attachment (`LayoutTransitionRule.VideoAttachment`/`VideoTargetLayoutId`/`VideoTargetElementId`/`VideoTargetTag`), and `PublishedMotion` carries it into the take. `ScorebugCanvasView.TryPlayVideoSwap` plays an Object attachment inside that object's bounds and a Tag attachment over the matching tagged video element bounds; an object or tag with no target falls back to `FullFrame`. `NodeService` copies `VideoAnimations` with the show.
- Display Studio's **Layout Conditionals** and **Layout Settings** buttons live on the LAYOUT card next to the layout strip, not on the DISPLAY card. The ready-made score motions in the rule picker carry stable ids (`MotionClip.ScoreAnimationPreset("Pop").Id == "score-preset-pop"`), so the picker finds the same clip after save and reload.
- Element logic `ElementLogicAction.Shake` shakes the element left and right (`ScorebugCanvasView.StartLogicShake`, labelled "Shake (while matched)") while its rule matches; clearing the rule calls `StopLogicShake`, which puts the element's own `RenderTransform` back. Pulse, Flash and Shake loop only while matched.
- A preview is not a take. In Live Switch a state chip and a layer chip only stage the change in the preview monitor; TAKE publishes it. A layer take goes through `PublishPartChanges` (one serial, save and hand-over per group/motion) so it leaves on the part motion. Live Switch receives `AutomationRuntime` so its program monitor, preview monitor and thumbnails draw active Layout Conditionals through `Effective`; thumbnail cache keys cover the effective layout. Live Switch refreshes on a background dispatcher turn after a take so the audience transition renders first. `PreviewSync.LastChange` distinguishes Main from Live changes; non-LiveSwitch preview surfaces ignore Live-only changes. `ProgramSelection.Sync` raises `Changed` only when selection, staged layouts, display/layout names or published indexes change, never for a layer edit or layer take.
- Sounds play through `CueSounds.Play(path)`: the layout going on air, a state being chosen or taken, and a layer switching off. A blank path, a missing file or a file the machine cannot decode does nothing.
- A score motion has an **Affects** target: the layer (or group) it moves. `ScoreAnimationRule.TargetId` and `DefaultScoreAnimationTargetId` hold it, `ScoreMotionTargetFor(amount)` answers the value's row first and then the default's target, and an empty target keeps the automatic behaviour (the score layer, or the whole frame). An explicit target is never remapped to the other side: a rule aimed at the away score layer moves and plays only for away, and a home press leaves both scores still. With no target, the side that scored is used. The canvas removes the other side's score layer even when both share a group. A targeted motion must leave every other layer still.
- The **Spin flip** score preset mirrors the built-in Jump + flip value transition: lift off, turn a full 360° on the vertical axis (`ScaleX` through 0 and −1), drift and land. It has no planar `Rotate` track, and every key ends on the phase length so a configured seconds value stretches the whole turn.
- A state pair can name its animation: the pair row in Layout Settings offers the state's own hand-over, the built-in presets, the Transition Builder clips and the saved animations. Choosing "State's own hand-over" removes the pair, so the arriving state's `TransitionClip` is used again.
- A layout's video hand-over is `TransitionVideoPath` plus its mark-in, cut beat, chroma keys and attachment (`TransitionVideoAttachment`, `TransitionVideoTargetLayoutId`, `TransitionVideoTargetElementId`, `TransitionVideoTargetTag`). The saved ones live in the layout catalog's `VideoTransitions` and are managed in the **Video library…** window (`VideoTransitionWindow.Manage`): **New video transition…** to add one, **Use for this layout** to copy it onto a layout, **Edit…** to change it and **Delete** to remove it from every list. Choosing a file directly or clearing the layout's hand-over resets its attachment to `FullFrame`. `TransitionVideoPath`, `LayoutTransitions[].VideoPath`, `PublishedMotion.VideoPath` and the library paths are in `NodeService.AssetPaths`, so they travel to a node.
- **Division record on one record item.** `ScorebugElement.RecordIncludesDivision` is per element and defaults to `false` (`None`): `{{HOME_RECORD}}` / `{{AWAY_RECORD}}` print `8-2`. Set it to `true` (`Parentheses`) and the element prints `8-2 (2-1)` when the team's division record is set. When only the division record is set, a record item prints `3-3` (`None`) or `(3-3)` (`Parentheses`); `{{HOME_DIVISION_RECORD}}` / `{{AWAY_DIVISION_RECORD}}` follow the same choice and print nothing when empty. Display Studio's **Division record on this item** dropdown writes the primary selected element directly as well as group edits, so choosing it on a single item sticks and survives moving or reloading the item.
- A pair or storyboard video is a **take** property, never a design edit. `ApplyLayoutPair` and `PublishStoryboardScene` write `LayoutMotion.VideoPath`/start/cut/keys into `PublishedMotion`; `ScorebugCanvasView.WithHandover` applies them to a copy. The layout's own `TransitionVideoPath` must survive, or a one-off pair would override every later plain take.

## 10. Replay, cameras and streams

- Replay Switch: one fill has **one start bar** (where the replay begins) and **one speed bar** (the rate). There is no second position bar. A take puts the fill on air on the frame it holds; ▶ is the only thing that starts it, and it always rolls from the start point. Do not add an automatic play to a take.
- CLEAR goes through `MediaSession.LeaveReplay`, which now calls `MediaPlayback.ClearOnAir`. Dropping the decoders alone left the replay cue on air and the audience on its last frame.
- `CameraFeed` captures at the device's own rate. `CameraSegment.Fps` is the rate the clip was written at; `Export` and the replay decoder use it. Never introduce a fixed capture rate: a slow replay then has only a few frames and looks choppy.
- A value crossing owns its own opacity while it runs. `ScorebugTextBlock.ApplyStyle` must not write `TextOpacity` while `_animating`, or the empty beat of `HoldSwap`/`HoldCut` ends on the next clock tick.
- `HoldSwap` and `HoldCut` hold for exactly `TransitionHoldSeconds`, whatever `TransitionSeconds` is. `ScorebugRender.UpdateText` handles them before the cut/snap guard and `TryPlayHoldSwap` uses the hold time for the blank beat (after the fade-out for `HoldSwap`, from the start for `HoldCut`). A repaint or a newer value during the beat goes through `_holdLandingText` and must not restart the beat.
- Timecode prints `HH:MM:SS:MS` (hours, minutes, seconds and two finer digits), `HH:MM:SS` or `HH:MM`, chosen by the element's `TimecodeFormat` (`null`/"Seconds"/"Minutes" in `TimecodeOptions`). The full form is time of day `HH:mm:ss:TT`, not a frame counter. A view with `{{TIMECODE}}` refreshes every 40 ms (`UsesTimecode()`); without it the wall clock ticks once a second.
- Stream Studio (`LiveBookWindow`) is testing-only and very broken: opening it from Control Room or Live Switch shows a warning disclaimer first, and the window keeps a disclaimer banner in its header. It and Live Channel (`LiveChannelWindow`) render on the dispatcher. Keep their rates modest (30 and 20 a second). The picture follows the display's chosen raster up to 4K (`BroadcastStandards.FrameSize`), raised to the layout's own size when the artwork is larger; there is no 1080p cap. A 4K push uses a 24 Mbps x264 target and a 3840 px scale limit, a 1080p push keeps 6 Mbps. A stream surface needs `liveValues: true`, or it keeps the picture it was built with.
- `ScorebugCanvasView.LastScoreMotionName` names the score motion the view last played. The smoke suite uses it to prove a +2, a +3 and a default each play their own rule.
- Replay Switch and Talkback both have **pages**: a page strip under the header, up to 8 pages, `+` adds one and `−` removes the current one (an empty or missing page falls back to page 1). A page holds that desk's own state — the two fills for the replay desk, the three lines for talkback. A page change never takes anything to air and never stops a rolling replay or closes a held talkback line: the desk refuses the change and says why. The replay pages are saved in `replay-switch.json`, the talkback pages in `talkback.json` (`Pages` plus the current `Page`, with the old `Lines` field kept so an older build still opens).

## 11. Players, rosters and macros

- A player's details are Number, Name, Position, **Class** and Group. Class is free text (FR, SO, JR, SR or anything else), trimmed to 24 characters, saved in `rosters.json` and carried into `SelectedPlayer.Class`. It is part of `PlayerFields.Fixed`, so `{{PLAYER:HOME:Class}}` and the studio's player-field picker offer it, and it is part of `GameEngine.PlayerSignature`, so a class-only edit repaints the graphic. A roster import (`RosterFiles.Clean`) and the export/report keep it.
- `MacroActionKind.PlayerOnAir` puts a chosen player on air for one side. It goes through `GameEngine.SelectPlayer`, the same cue as a click in Rosters, so the name, number and stats print at once. An empty or unknown player does nothing.
- **Macro layout guards and data layers.** `MacroAction.OnlyIfLayoutId` is an optional guard for `LayoutState`, `LayoutLayer`, `LayoutGroup` and `LayoutData` steps: the step runs only while that layout is on air for its display (checked through `PublishedLayoutsOf`, so a staged layout does not count), otherwise it is skipped. `MacroActionKind.LayoutData` turns every layer that shows a data token on or off (`Home` false = off): `LayoutId` empty targets every layout on every display, and a set `LayoutId` restricts it to one layout. `ScorebugCatalog.SetDataLayersVisible(layoutId, token, visible)` matches `Content` and `IconToken` case-insensitively and returns false when nothing shows that data. Display Studio's macro editor offers **Data layers**, a **DATA FIELD** picker (such as Play clock), an **All layouts** target and an **Only run if the display is on this layout** guard with its layout picker.
- A live clip pauses on the frame it holds, on the fill, the preview and the audience. A pause must not wipe or restart the position, and it must reach the session when the session's current cue is that clip, or the cue's own roll flag when it is not.
- The Mark In scrubber in the video transition editor and in Live Clips is a designed control (`TransitionScrubberStyle`, `LiveClipScrubberStyle`): a rounded theme track, an accent fill to the mark and a round handle. Do not leave it as a default Slider.

## 12. Clocks, flags and custom timers

- The game clock shows Clock, Final or **Halftime** (`GameClockMessage.Halftime = 3`). The template prints `Halftime`, or `HALFTIME` when the element's all-caps setting (`downCaps`) is on. Radio buttons on the control panel offer all three, and macro steps clamp the value to 0..3.
- **Clock Shows in macros and conditionals.** Macro conditionals and automation rules can read `AutomationField.ClockMessage` (**Clock Shows**, canonical words `Clock`, `Final`, `End of Reg.`, `Halftime` through `AutomationRules.ParseClockMessage`/`ClockMessageLabel`) as a text condition, and `AutomationActionKind.ClockMessage` changes what the audience clock prints while keeping the time underneath. A macro's own `MacroActionKind.ClockMessage` step sets the same game clock message. `MainWindow.RunAutomationCommand` and `MacroRunner` both call `GameEngine.SetClockMessage`.
- Every flag name is title case (`GameEngine.PenaltyTypes`, `PenaltyTypesBySport`). `GameEngine.TitleCasePenalty` lifts old sentence-case values and keeps small joining words lower ("Hit by Pitch", "Back of Stick", "Helmet-to-Helmet"). `SetPenalty` stores title case, `Load` title-cases older shows, and the control panel toggle reads **No Flag** / **Flag Down**.
- A custom timer can be made with `AddStat(..., overrun: true)`: `GameStat.ClockOverrun` lets it keep counting below zero down to -359999 (signed display `-MM:SS` via `ClockFormat.FormatSigned`, and `ClockFormat.TryParse` accepts a leading `-`). A timer without overrun still stops at 0:00. The Add Stat dialog has a **Keep counting past 0:00 (overrun)** checkbox for countdown timers.
- A custom timer can count down to a real-world time with `AddStat(..., targetSeconds: 16*3600+30*60)`: `GameStat.ClockTargetSeconds` stores seconds since midnight and `ClockTargetAt` stores the next occurrence. `ClockFormat.TryParseTimeOfDay` accepts `4:30 pm`, `4:22:05 pm`, `16:30` and `4 pm`; `ClockFormat.FormatTimeOfDay` prints it back. `Tick` follows the wall clock, stops at 0:00, and `ResetStatClock`/`ToggleStatClock` re-arm the next occurrence. Typing an exact time clears the target.
- Hardware owns the clock, score and period. `ApplyHardwareSnapshot` clears `ClockMessage` back to `Clock` whenever a controller frame carries live values, so a software Final or Halftime cannot survive a hardware update; `Tick` stays paused while `HardwareControlled`.
- **Last Down.** The button and remote label read **Last Down** (keybind label **Recall Last Down**). Recall restores the previous published down, distance, ball spot, possession and side, like the Daktronics Recall Last Down key. Live hardware updates call `MarkPublished` so Last Down arms from controller changes; a repeated controller frame carrying the replaced values is held off until the controller sends a new down, and `ClearHardwareDownHold` resets the hold when a controller session starts or stops.

## 13. Work Together (multi-machine collaboration)

- **Work Together** is the live multi-control-machine link. It lives in `OperationsState.Collaboration` (`CollaborationSettings` in `src/Scoreboard.Core/Collaboration.cs`), is configured on **Control Room → Operations → Work Together**, and is owned by `MainWindow` through `CollabLink` (`src/Scoreboard.Desktop/CollabLink.cs`) so it keeps running when the Operations window is closed.
- Shared parts are `game`, `design`, `venue`, `media`, `camera` and `preview` (`CollaborationSections.All`). Everything is shared in both directions and there are no per-part share switches. `media` carries the media library, playlists, folders, media tags, camera slots/routes, programme route and quick buttons; `camera` carries `CameraRouting.Active` so a camera take reaches every machine's outputs and venue channels; `preview` carries the shared preview state in `PreviewSync.cs` (MainWindow selected/output display and staged layouts, Live Switch preview display/index/staged state/layers) so every open preview surface on every machine shows the same preview.
- Running clocks have one owner: `CollaborationRules.GameTickOnly` masks the running clock fields, and `CollabLink.ScanLocal` ignores a tick-only game change when the local section origin is another machine. A real edit (score, pause/start, expiry) still bumps the version and takes over the origin, so two machines do not bump the game version against each other.
- The transport binds `IPAddress.Any` on TCP 8792 by default, because Tailscale, other VPNs and routed LANs do not reach loopback. Peers are full URLs (`http://100.x.y.z:8792` or a MagicDNS name) in `CollaborationSettings.Peers`, normalized by `CollaborationRules.ParsePeers` (lines, commas and semicolons; `http://` is added when missing; `#` starts a comment in a line).
- Each exchange carries every section with its Lamport `Version`, `Origin` machine id, SHA-256 `Hash` and JSON `Data`. `CollaborationRules.IncomingWins` picks the higher version, then the higher origin id, so every machine converges on the same winner. The body is sealed with AES-GCM and signed with HMAC using the shared token (`FailoverLink.Seal`/`TryOpen`); a token is required before the link starts.
- **Instant push.** `CollabLink.NotifyLocalChange()` starts a 25 ms coalescing dispatcher timer, and `MainWindow` subscribes every shared source (`_engine.Changed`, `_scorebug.Changed`, `_venue.Changed`, `_venue.Store.Saved`, `_session.StateChanged`, `CameraRouting.Changed`, `PreviewSync.Changed`, `_program.Changed`) to it, so a local edit scans and exchanges at once instead of waiting for a poll. `CollabLink.Tick` stays as the fallback (scan every ~200 ms, exchange every ~500 ms). If a local edit arrives while a peer exchange is in flight, `ExchangeAsync` sends it again as soon as that exchange finishes; unsubscribe all of those handlers and dispose the link on close.
- Applying a remote section goes through `MainWindow.ApplyCollabSection`: game uses `LoadFromState` and republishes the output copies, design uses `ScorebugCatalog.ApplyDocument`, venue uses `VenueStore.Replace`, media uses `MediaSession.ApplyProduction`, and camera uses `CameraRouting.Replace`. Keep these applies on the dispatcher; never let a remote apply trigger a local version bump back out.
- Media library files are still per machine in `CollabLink`; do not promise file transfer in the Work Together UI. Library entries and camera routes are shared. Output nodes still receive referenced assets through `NodeService` packages.
- Preview surfaces follow `PreviewSync.Shared` and `PreviewSync.Changed`; keep `PreviewSync.Updating` around captures so a remote apply cannot echo back out as a new version. Any new preview window must subscribe to `catalog.Changed`, `engine.Changed`, the relevant store/playback change and `PreviewSync.Changed`.
- Core tests cover peer parsing, normalization, tie-break, two machines editing different parts, concurrent same-part edits, an offline machine catching up, the game clock owner and the shared preview section.

## 14. Stage 2: frame-anchored telestration

- The Stage 2 model is `src/Scoreboard.Core/Annotation.cs`: `AnnotationDocument` (schema 2), `AnnotationSet` (one angle or shared across angles), `AnnotationMark` (tool, frame, presenter, color, width, normalized 0..1 points, text, arrows, number), `AnnotationFieldLine` (per-camera line of scrimmage/line to gain calibration) and `AnnotationStore` (`.annotations.json` beside the clip, atomic save with `.bak` recovery, schema migration from b1.3 live-only stroke/zone JSON).
- Marks are vector and frame-anchored: a stroke stores the frame captured at pointer-down, so scrubbing away and back brings it back and a 4K burn-in re-renders crisply. Points are stored in picture coordinates, never window pixels.
- `AnnotationRenderer.cs` draws every tool for the review preview and burn-in and applies the shared pen shadow to all of them. `TelestrationLayer.cs`/`TelestrationToolbar.cs` are the reusable overlay and 32 px labelled tool row (number-key reachable), with all Stage 2 tools, color/width presets, high-contrast pair, undo/redo, repeat-last-stroke, eraser, clear confirmation, sets, presenter fields and field calibration. `AnnotationExport.cs` burns a clip range or still with ffmpeg and saves the annotation document beside the output; a missing ffmpeg returns a clear message.
- **Configurable pen shadow.** `PenShadowSettings` in `Theme.cs` holds the one shadow for every pen surface (`AnnotationShadowEnabled` default true, `AnnotationShadowColor` default `#000000`, `AnnotationShadowSize` default 2.5, clamped 0..10); `PreferencesStore` saves them in `preferences.json` and normalizes bad values. The Telestrator Window toolbar has **Shadow: On/Off**, **Shadow Color** (color picker swatch) and **Shadow size** (0–10, 0 = off). Settings apply immediately to live ink and zones in `OutputWindow` (via `DropShadowEffect`) and to `AnnotationRenderer` for the review desks, saved clip overlays and export; `PenShadowSettings.Changed` repaints open surfaces. `OutputWindow` exposes `AnnotationShadowEnabled`, `AnnotationShadowColor` and `AnnotationShadowSize` for tests.
- The Replay Booth, Live Clips and the **Telestrator Window** (`OutputWindow` with annotation tools open) use the shared layer/renderer. Replay Switch has no telestration layer, toolbar or Draw toggle. `MediaSession`/`MediaPlayback` expose `CurrentAnnotations`/`SetClipAnnotations` for saved clip drawings on output. The live-output path keeps its shared `AnnotationBoard` behavior.
- The Show window's macro header buttons all use `MacroHeaderButton`/`MacroHeaderAccent` (FontSize 12, padding 12,8, MinHeight 34); `+ New macro` uses the accent style and MinWidth 116 so it matches the other header buttons.
- `AnnotationRemote.cs` publishes the current document, frame, camera, presenters, optional frame JPEG and annotated clip metadata; `RemoteControl.cs`/`RemotePage.cs` expose `/api/annotations/current`, `/api/annotations/clip`, `/api/annotations/frame` and `/api/annotations/video` and draw the annotated frame/clip on the remote page. Call `PublishDocument`/`Clear` from the desk.

## 15. Stage 3: review library

- The Stage 3 model is `src/Scoreboard.Core/Cutups.cs`: `PlayRecord` (full captured game state, custom values and `ReplaySelection`), `PlayFilter` (populated fields are clauses; AND by default, `MatchAny` = OR; `Describe()`), `SavedPlayFilter`, `Cutup`/`CutupEntry` (Play, TitleCard, SectionBreak, trims, transition, optional filter recipe, `RebuildCutup`), `PublishRecord`, `ReviewLibraryDocument`, `ReviewLibraryStore` (atomic JSON per game under `review/<game>.json` with `.bak` recovery), `PlayMigration` (b1.3 marked replays keep tags/rating/clock/period/score) and `AnalystReport` (printable HTML report and pre-game sheet).
- `ReviewHub` (`src/Scoreboard.Desktop/ReviewHub.cs`) owns the live game's library for the desktop windows and the phone remote. `ReviewHub.Current` is attached by `MainWindow`; `LogCurrent`, `UpdatePlay`, `DeletePlay`, `Save`, `Snapshot` and `ActiveSelection` are marshalled to the UI dispatcher. `EngineChanged` and `SessionChanged` merge b1.3 replays into the log once. Detach it on main-window close.
- `PlayRecord.ToString()` returns `Summary` and the PLAYS list uses `Summary`; saved views and cutups have `ToString()` returning `Name` and their pickers use `DisplayMemberPath = "Name"`, so no Review Library list shows a CLR type name.
- `CutupsWindow` (window scope `WindowKeys.Cutups`) has PLAYS, CUTUPS and REPORTS tabs on the themed `VenueTabItem` chips with window-level themed list brushes. Open it from the Control Room's **REVIEW LIBRARY** card or Replay Switch's header buttons **Log Play**, **Plays**, **Cutups** and **Reports** (`Plays`/`Cutups`/`Reports` open or switch to that tab); there is no standalone Review button or Review strip in the main window. Logging is also available from F9 and the remote's **PLAY LOG**; the Replay Booth is the referee review hub and does not log plays; corrections replace a play by id so its clip, drawings and cutup place stay. The REPORTS preview shows a themed placeholder until a report is built and applies dark CSS to the preview in a dark theme; saved/opened HTML stays print-friendly white. The Cutups tab builds manual or recipe-driven cutups, applies trims, title cards/section breaks and transitions, and publishes `Video`, `AnnotatedVideo` or `ReviewPack` through `CutupPublisher`. Reports build the analyst report from the current filter or the pre-game sheet for a named opponent. Window shortcuts: `review.log` F9, `review.update` Ctrl+Enter, `review.delete` Delete, `review.report` Ctrl+R, `review.pregame` Ctrl+P, `review.publish` Ctrl+Shift+P.
- `CutupPublisher` validates every referenced clip before writing output and names the missing play; a review pack is a zip with `manifest.json`, `cutup.json`, `report.html`, `annotations/` and `README.txt`. Video publishing uses ffmpeg and normalizes to 1280×720@30 with no audio; annotated video burns the play's annotation sidecar through `AnnotationExport` on an STA thread. A publish records who, when, cutup, plays, filter description and outputs.
- The remote page exposes `GET /api/plays`, `POST /api/plays/log`, `POST /api/plays/update` and `POST`/`DELETE /api/plays/delete`; `RemoteControl` reads a thread-safe `ReviewHub.Snapshot()` and edits go through the same hub.
- Core tests in `tests/Scoreboard.Core.Tests/Stage3Tests.cs` cover filter algebra (AND/OR), report totals against a hand-counted game, cutup rebuilds, publishes, legacy replay migration, persistence/backup, and the Clock Shows field/action labels and matching.

Happy coding!
