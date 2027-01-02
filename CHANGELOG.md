# Changelog

Newest first. One section per version. Every entry comes from a commit on the branch or from the
working tree for the version below.

## b1.3

### Control Room wiki, refreshed screenshots and website feature pages

- **Wiki Control Room section.** The wiki now has a [Control Room](https://github.com/lhultimate/ScorePlus/wiki/Control-Room) overview and one dedicated page for each of the 27 Control Room windows, from Display Studio and Content Studio to Camera Switch, Replay Switch, Broadcast Core, venue tools, League Operations and Operations. Existing pages were updated for current b1.3 behaviour, including 10 dB sound meters, Multiview meter labels, layer locks, per-layout MASTER A/B, the Visitors roster default, Control Room window independence and fill C–L keybinds. The home page, sidebar and Window Gallery link the new pages and current screenshots.
- **Refreshed screenshot set.** `tests/Screenshots` now captures every Control Room window with the seeded Portland vs Seattle show, writes to `site/assets` by default, seeds a venue canvas and rundown, and exits cleanly after writing. Screenshots include the refreshed main console, Display Studio, Show/Macros, Multiview, Replay Booth, Statistics, Media and all 27 Control Room surfaces plus the hub. `CameraFeed` gains a test-only synthetic camera mode (`SCOREPLUS_SYNTHETIC_CAMERA=1`) used by the screenshot tool, so generated public images never capture real webcam frames.
- **Website feature tours.** The website home page now points to seven static feature pages: `control-room.html`, `broadcast.html`, `venue.html`, `league-ops.html`, `studio.html`, `stats.html` and `media.html`. Shared styling was extended for the new page layouts, screenshot panels and navigation while `script.js` stayed unchanged.
- **Verification note.** The screenshot generator was built in Release and ran to completion, writing all PNGs; the generated images were inspected for camera privacy and blank frames. Wiki and website internal links, anchors and asset references were checked with a script; the website pages were not opened in a browser.

### Display Studio layer lock buttons stay visible

- **Layer lock buttons no longer hide behind scroll bars.** The Display Studio layer list now disables its horizontal scroll bar and keeps vertical scrolling only. Long layer names trim with an ellipsis, so every row fits the panel and the lock button stays visible beside the vertical scroll bar.
- **Verification note.** See build and harness results reported with this change; the layer list was checked with long layer names in a temporary WPF harness.

### Sound meter 10 dB scale, Multiview L/R labels and hidden empty CLIP badge

- **10 dB sound meter scale.** `MasterSoundMeter` now marks its dBFS scale in 10 dB steps: **0, -10, -20, -30, -40, -50, -60**.
- **Multiview meter labels.** Each multiview camera tile's stereo meter now shows **L** and **R** above its two channel bars and prints the dBFS scale labels **0, -10, -20, -30, -40, -50, -60** beside the bars. The meter frame is wider to fit the labels.
- **Empty CLIP box removed.** The main-window master sound meter hides its CLIP badge when no channel is clipping, so there is no empty box beside **MASTER SOUND**. The red CLIP badge still appears while a channel clips.
- **Verification note.** See build, test and harness results reported with this change; the meters were checked by a temporary WPF harness, not by eye.

### Replay switching fixes, per-layout MASTER A/B, Show clip fills and CLEAR ALL

- **Replay CrossFade and switch animations.** A layout with full-screen MASTER A/B on no longer draws its layout video boxes tagged MASTER A/B, so a replay is no longer painted twice when a layout places one of those boxes. `VideoSurface` now clears any old switch overlay and stops its decoder/timers before starting a new take; video hand-over cut timing starts when the clip opens and a guard timer clears media that never opens. Cut, Fade, Slide, Zoom, CrossFade, DoorOpen, DoorClose, Flip and Wipe were checked with a temporary WPF harness; the Desktop Debug build passes.
- **MASTER A/B full-screen setting belongs to each layout.** `ScorebugLayout.MasterFullFrame` replaces `ScorebugDisplay.MasterFullFrame`; Display Studio's LAYOUT bar checkbox reads **MASTER A/B fills this layout's whole screen** and edits the layout through undo/redo. `ScorebugCatalog.SetMasterFullFrame(layoutId, enabled)` targets a layout. The setting saves in `scorebug.json`, `.spl`, `.spd`, `.spg` and Work Together's design document, and copies with a layout.
- **Stats tab opens on Visitors.** `RosterDock` starts on the visitors' roster side and `GameControlWindow` resets to Visitors whenever the Rosters tab is entered from another tab.
- **Control Room does not require staying open.** Windows opened from the Control Room (Display Studio, Show, Live Switch, Live Clips, Live Channel, Camera Switch, Replay Switch, Feed Manager, Multiview, etc.) are owned by the main console instead of the Control Room. Closing the Control Room leaves them open; reopening it focuses or adopts an already-open window instead of opening a second copy.
- **CLEAR ALL live outputs.** Camera Switch, Replay Switch, Show and Live Clips headers have a **CLEAR ALL** button wired to `MediaSession.ClearLiveOutputs()`, which takes every clip, image, replay (on air or staged), background audio, live camera and microphone off every live output while keeping the library, folders, playlists, loaded fills and published layout. Existing per-target and per-replay CLEAR buttons stay.
- **Show clip monitors choose any fill.** The Show header has CLIP 1 and CLIP 2 fill pickers (`ClipFillASelector`/`ClipFillBSelector`) for FILL A–L. `MacroDock.ShowClipFillA`/`ShowClipFillB`, `ShowFillName` and `SetShowClipFill` drive the two monitors' headings (`CLIPS · FILL C`, etc.), pictures and captions. The choice lives on the shared macro board for the session and defaults to Fill A and Fill B.
- **Verification note.** Core tests and Desktop/UiSmoke builds were run for this change; UI layout and live hardware were not visually inspected or tested.

### On-air team and drive stats, advanced sound meters, live replay scrubbing and fill C–L keybinds

- **STAT DATA + and on-air team/drive stats.** Display Studio's **PLAYER DATA +** button is now **STAT DATA +**. Its picker keeps every selected-player value and portrait and adds all calculated team stats (combined, HOME and AWAY), current drive fields, last drive fields, every recorded drive, and drive totals/averages. New Core tokens bind them straight from the live game: `{{TEAM:Total yards}}`, `{{TEAM:HOME:Total yards}}`, `{{TEAM:AWAY:Total yards}}`, `{{DRIVE:Yards}}`, `{{DRIVE:LAST:Result}}`, `{{DRIVE:HOME:2:Yards}}`, `{{DRIVE:COUNT}}`, `{{DRIVE:HOME:COUNT}}`, `{{DRIVE:HOME:AVG_YARDS}}` and aliases. No new saved fields are needed: `GameState.Analytics` already saves with the game and travels in Work Together and node packages.
- **New Roster capitalization.** The roster header button, prompt title, tooltips and default new-roster name now read **New Roster**.
- **Replay Switch rewind updates while dragging.** Dragging a fill's rewind bar now refreshes that fill's replay preview while the bar is moving (steady 100 ms updates) instead of waiting for release; the final point still shows after release and the mark journal stays debounced.
- **Advanced sound meters.** `SoundLevelMeter` and `MicrophoneFeed` now expose stereo L/R peak, RMS, slow peak hold and a clip latch. The main rail's **MASTER SOUND** meter and `SoundMeterView` show two segmented dBFS bars with inner RMS bars, peak-hold markers, clip badges, scale ticks and numeric L/R peak/RMS readings. Multiview camera tile bars are now compact stereo meters with segmented colour bands, RMS overlay, peak-hold markers, dB ticks and clip highlighting. Hardware audio was not tested.
- **Fill C–L keybinds.** Settings · Keybinds now lists target, take, cut and clear actions for Camera Switch fills C–L, and target, take and cut actions for Replay Switch fills C–L. Target C–L default to `3 4 5 6 7 8 9 - = /`; take/cut/clear C–L start unbound so the operator can assign them. Keybind file version 2 adds the new target defaults once to an older `keybinds.json`.

### New Panel removed, remote custom value sync and no remote timeout clock

- **New Panel feature removed.** The main-window top-bar `⧉` **New panel** button is gone, along with `MainWindow.OpenControlPanel`/`OpenNewPanel`, the control-panel list and its sync loops, the `panel.new` remote action, and `GameControlWindow`'s New Panel chain. `GameControlWindow` stays only as the UI smoke test host for `ControlPanelView`.
- **Phone remote timeout clock removed.** The remote page no longer shows a TIMEOUT CLOCK card or its TO +1 / reset buttons; `/api/state` no longer sends `timeoutClock`/`timeoutRunning`, and the remote `timeoutclock.set` action is removed. Desktop timeout clock features, templates, macros and reports stay.
- **Remote custom values sync reliably.** Custom value inputs use a dedicated `data-stat-id` attribute, update from desktop changes on each poll (even while focused if the operator has not typed unsaved text), and support add, set, +/− step and remove through the remote API. UI smoke checks now cover these remote custom value actions and the removed timeout clock.

### Multiview label placement, fitted tile images, report upgrades and Lock button label

- **Multiview names can move around and sit outside tiles.** A new wall-wide `MultiviewLabelPosition` setting (LABELS row **POSITION** picker) offers inside and outside placements at top/bottom left, center and right (`TopLeft`..`BottomRight`, `OutsideTopLeft`..`OutsideBottomRight`, default `BottomLeft`). Outside placements put each name in its own row above or below the tile picture so it covers nothing; inside placements overlay the picture at the chosen corner/edge. The setting saves in preferences, wall JSON/Work Together wall, `.spml` (`MultiviewLayoutDocument.LabelPosition`, nullable for old files) and browser `/multiview` state (`multiviewLabelPosition`), and the browser wall renders all 12 placements on tiles and the enlarged view.
- **Spacer/fill images fit instead of oversizing.** `FillImage` on blank/spacer and empty fill tiles now uses a fitted `Uniform` (contain) centred image over `FillColor` instead of the border photo's crop-to-fill brush; the browser wall uses `background-size: contain`. Border photos still cover the gaps.
- **Talkback Lock button.** The line button reads `LOCK · OFF` when unlocked and `LOCK · ON` when latched. Clicking it latches the line; start happens before latching so `StartTalk`/`EndTalk` cannot clear the latch.
- **Game report additions.** `GameReport.Build` now includes **Calculated team stats** (`GameStatCalculator.Team`), **Drive stats** (team, start/end period and clock, possession, plays, yards, passing/rushing yards, result, notes, manual/auto and drive counts), **Scoring timeline** (`ScoreEvent` rows with score after), **Play by play** (period, clock, team, drive, down/distance, play type, yards, scoring, players, description), **Player play summaries** and per-roster **Calculated player stats** (`PlayerStatCalculator.Derived`), all printable and escaped. The Cutups Reports tab adds a **Game report** action using the live game state and rosters; existing report content and Analyst report behaviour stay.
- **Verification note.** Core tests passed, including `.spml` label-position round-trip and new game report sections/rows; Desktop Debug and UiSmoke builds passed. The new picker, outside-label layout, fitted images and report layout were not visually inspected.

### Multiview tile backdrops, replay fill freeze fix and talkback across Work Together

- **Multiview spacer and empty-fill backdrops.** Blank/spacer tiles and all replay, camera and live-clips fill tiles now carry `FillColor` and `FillImage` in `MultiviewTileBinding`, `MultiviewLayoutTile`, wall JSON/Work Together wall messages and `.spml`, and the browser `/multiview` wall sends `fillColor`/`fillImage` as cached data URLs. The tile editor shows colour (picker/swatches/reset) and image (Choose/Remove) controls for blank and fill tiles. Empty fill tiles and spacers draw only the chosen image over the chosen colour (or solid black), with no hint text. The `No replay loaded` default and `No clip loaded`/`No camera loaded` hints are removed from the desktop and browser walls.
- **Replay fill freeze fixed.** `ReplayBoothController.PreviewSegments` no longer caches empty snapshots or pruned clip paths; it retries empty cameras after 1.25 s and refreshes stale cameras, with forced refresh on source load and take. `ReplaySwitchWindow` takes using the fill's recorded moment against the fresh session snapshot, keeps the fill preview and on-air replay aligned, and uses replay-only transport state (`MediaSession.ReplayTransportPlaying`) instead of the background audio state, so play/pause rolls and holds the replay correctly. `ReplayFeed` no longer loses an Open while its old thread exits and seeks clamp and report the frame actually decoded.
- **Talkback across Work Together machines.** Work Together exchanges now carry each machine's microphones and speakers/headsets (`CollaborationExchange.TalkbackDevices`), recorded in `talkback-peers.json` along with node health devices. Each talkback line lists remote microphones and remote audio outputs in its dropdowns (`MicrophoneId` persists `local:<index>` or `peer:<nodeId>:mic:<index>`). Work Together and node listeners accept raw 48 kHz/16-bit/mono talkback PCM and stream a chosen remote microphone over HTTP; local mic → remote headset, remote mic → local headset and remote mic → remote headset are supported with Work Together token checks.
- **Per-line talkback controls.** Every line has **LOCK · OFF/ON** to latch talkback open or closed without holding, and **BYPASS MIX · ON/OFF** to choose whether talking mutes the programme mix (`BypassProgramMix` defaults on and saves in `talkback.json` and shared talkback pages); toggling while talking applies immediately and releasing/locking off restores the mix.
- **Verification note.** Core tests passed, including `.spml` fill backdrop round-trip and Work Together talkback device field normalization; Desktop Debug and UiSmoke builds passed. New controls/walls were not visually inspected; replay fill, live cameras and multi-machine talkback/headsets were not hardware-tested.

### Game stats per period, editable drives and auto-play distance fix

- **Yards, passing, rushing, plays, points and time of possession for each period.** `GameStatCalculator.Team` now adds per-period rows (`Yards · Quarter 1`, `Passing yards · Quarter 1`, `Rushing yards · Quarter 1`, `Plays · Quarter 1`, `Time of possession · Quarter 1`, `Points · Quarter 1`, and overtime labels such as `OT`) using each play's period and the new per-period possession tracking (`GameAnalytics.PeriodPossession`, `AddPossession`). A `Drives` row shows drive counts and average yards per drive.
- **Editable drives.** `GameDriveRecord` records team, drive number, start/end period and clock, possession time, plays, yards, passing/rushing yards, result and notes. Drives fill in automatically from plays and possession time; manually edited drives keep their values. The Game tab has a new **DRIVES** card with **＋ Add Drive**, **EDIT** and remove buttons, plus an **Edit Stats** dialog for team totals (yards, turnovers, drives, plays and time of possession). `GameEngine.SaveDrive`, `RemoveDrive` and `SetTeamStats` save with the game and support Undo.
- **Auto-play distance fix.** After pressing Next Down, repeated distance changes (for example 1st & 10 → 2nd & 9 → 2nd & 8) now update the same play from the original snap distance. The play shows `1st & 10`, 2 yards, and `1st & 10 → 2nd & 8` instead of `1st & 9` or 1 yard.
- **Verification note.** The core test suite passed with new tests for repeated distance adjustments, per-period stats, automatic and manual drives, edited team totals, drive add/remove and save/load. Desktop Debug and UiSmoke builds passed. The new DRIVES card and both edit dialogs were not visually inspected.

### Canvas resize centering, operator-facing text cleanup

- **Canvas-only resize keeps items centered.** With **Resize items** off, a layout resize keeps every item's size and font and shifts each item by half the width and height change, so items keep the same place relative to the canvas center instead of drifting toward the left or top.
- **Stage labels removed from the interface.** Operator-facing text no longer shows roadmap stage numbers: the League Operations heading, Broadcast Core, Game Day Bridge, Show Control, Venue Canvas, Venue Redundancy, Safety & Compliance and Review Library notes, the Operations window title, the Transition Builder and Animation Maker titles, and the machine-role status tooltip. The League Operations window text was not visually inspected.
- **Verification note.** The core test suite and Desktop Debug build passed, including the updated canvas resize test.

### Stage 3 league operations: officiating, data overlay, highlights, federation and compliance

- **Officiating Review Workspace.** `OfficiatingWorkspace` adds named reviewers with roles (Reviewer, SeniorReviewer, EvidenceCustodian, Coordinator), review cases with frame-synced cameras and frame-accurate marks, senior/coordinator-only decisions with a rule reference, and protected evidence export (SHA-256 manifest, optional HMAC-SHA256 signature) with verification. A controlled `CentralReplayGateway` outbox queues signed envelopes when offline and records send state for a central replay center. No network call is made by the module and no replay center was contacted.
- **Data Overlay Engine.** `DataOverlayEngine` ingests key/value tracking, scoreboard and league feed readings, binds fields to layouts with validation rules (nonempty, number, integer, bool, range, regex), keeps source timestamps and computes age-decayed confidence with an on-screen indicator. `ScoreboardTemplates` now resolves `{{DATA:KEY}}`, `{{DATA_CONFIDENCE}}` and `{{DATA_CONFIDENCE:KEY}}`; invalid or missing fields print empty. The engine is kept active from the saved document and updates on local or Work Together changes.
- **Auto Highlights and Publishing.** `HighlightQueue` detects candidates from review-library plays with clips/ranges/ratings/tags, accepts manual replay/PGM events, applies rights tags (blocked or approval required), provides an approve/reject queue, and exports only approved candidates with existing clips to Social, Stream or Archive folders with copied clip files and JSON manifests.
- **Multi-Venue Cloud Operations.** `MultiVenueCloudOps` combines the House venue registry, shared show packages with SHA-256 manifests and verification, per-venue derived tokens with HMAC request signing, timestamp skew and nonce replay checks, and a numbered failover journal that merges without duplicates. Offline recovery snapshots save and restore packages, journal and registry for disconnected venues.
- **Compliance and Reporting.** `ComplianceReportingState` keeps a normalized league rule profile, content holds and blackouts with scope and expiry, an incident log with resolution, and post-game operations reports that gather plays, cutups, publishes, checklist state, retention and incidents into printable standalone HTML (`ops-report-<stamp>.html`).
- **Persistence, sync and UI.** All five areas live in `league-ops.json` (`LeagueOpsStore`, atomic save with `.bak` recovery and audit history) and travel in Work Together's `windows` section (`WindowSync.LeagueOps`). The Control Room has a new **LEAGUE OPERATIONS** card (25) that opens `LeagueOpsWindow`, a themed five-page desk (Officiating, Data Overlay, Highlights, Federation, Compliance) using the operator theme brushes.
- **Verification note.** Core tests cover all five Stage 3 modules, token binding, permissions, evidence verification, package/request checks, report output and store save/backup/peer apply. Desktop Debug and UiSmoke builds and the core test suite passed. The new window and its pages were not visually inspected; no real replay center, data provider, social/stream target or remote venue was tested.

### Telestrator zone clear and black toolbar

- **Zone and Spot marks clear properly.** `AnnotationBoard.CompleteClear` now raises `ZonesChanged` after it clears zones, so every output removes the zone shapes at once on Clear or hold-fade instead of leaving them until the next mark is drawn.
- **Telestrator toolbar is black.** The drawing toolbar, its buttons, separators and value boxes use black/neutral dark grey instead of navy; the selected tool stays green and Clear stays red. The toolbar was not visually inspected.

### Multiview label style and per-tile names; main-window readout font

- **Bigger Multiview name labels in a chosen font.** The tile name plate now defaults to 22 px (range 8–72) and uses a font picked in the Multiview edit menu (**LABELS** font picker and size box). The choice saves in `preferences.json` (`MultiviewLabelFont`, `MultiviewLabelSize`), wall JSON, `.spml` and the browser `/multiview` wall.
- **Custom tile names.** Each tile's editor has a **NAME** box that replaces the source label on its name plate (desktop and browser). Empty keeps the source label. Saved in preferences, wall JSON, `.spml` and Work Together's shared wall, and carried to the browser wall as `name`.
- **Main-window clock font matches the other values.** The game clock, play clock, shot clock, stoppage and quarter value no longer use Consolas; they use the same Segoe UI family as the score, down & distance and custom values.
- **Verification note.** See the build and test results reported for this change. The Multiview labels, editor rows and browser wall were not visually inspected.

### Live layout object switching and canvas-only resize

- **Live layout objects can switch their layout from macros, conditionals and Live Switch.** A layout object (a Layout element placed on another layout, for example Projection Layout A) can show a different layout: `ScorebugCatalog.SetLayoutObjectSource(layoutId, elementId, sourceLayoutId)` sets the source and rejects missing targets or loops. Display Studio's macro editor has a **Layout object** step (host layout, layout object, new layout to show) that runs at once, with the optional on-air layout guard; layout conditionals have a **Layout Object** action that swaps the shown layout while the rule matches and restores the designed layout when it clears; Live Switch's SOURCES card has a **LIVE LAYOUTS** row with one layout picker per layout object, staged in the preview monitor and put on air with TAKE through the normal part motion. The staged choices sync in the Work Together preview section (`LiveObjectLayoutId`/`LiveObjects`).
- **Display Studio canvas-only resize.** A **Resize items** checkbox sits beside the canvas Resize button and presets (on by default). Checked scales every item with the canvas; unchecked changes only the canvas width and height and leaves item position, size and font where they are. The choice saves in `preferences.json` (`LayoutResizeItems`).
- **Verification note.** See the build, test and release results reported for this change. The new macro step panel, conditional action card, Live Switch pickers and resize checkbox were not visually inspected.

### Stage 2 canvas output, nested layout crop/transparent, Telestrator sizing and save sync

- **Venue canvas geometry on the real output picture (Stage 2 follow-up).** `VenueCanvasRules.Map` lays the layout out on the corrected unrotated board with Fill, Fit, Crop or Tile placement, then rotates and scales it into the canvas output raster. `VenueCanvasPresenter` captures the live source and paints the mapped frame (letterboxed in a Viewbox, never stretched) in the audience output (`OutputWindow` now takes the venue store and channel id), the Live Channel preview and MJPEG stream (stream size follows the canvas output raster) and node output (`NodeWindow` reads the package `venue.json`). Changing a canvas in Venue Canvas or receiving a venue update over Work Together refreshes open outputs. The new output mapping was not visually inspected or tested on LED hardware.
- **Nested layout object crop and transparent background.** In Display Studio, a Layout element placed on another layout has Crop left/top/right/bottom percentage boxes (each 0–49%, opposite pair at most 90%) and a **Nested transparent background** checkbox that also clears the nested layout's own backdrop. `ScorebugLayoutFeed` clips and arranges the embedded live layout for the crop (keeps shape and covers the box when Preserve aspect is on, stretches when off) and passes the transparent flag to the nested canvas view. The fields save in `scorebug.json`, `.spl`, `.spd` and `.spg` and sync in the Work Together `design` section.
- **Telestrator window sizing.** While the drawing tools are open the display picture is inset (`PictureHost` margin 18/14/18/10) so it is smaller above a bigger toolbar row; tool buttons are larger (44 px high, 15 pt), and **Clear** is a bigger bold white-on-red button so it is easy to find and press. The new picture and toolbar sizes were not visually inspected.
- **File saves and Work Together sync.** Every new field saves to its specific file type and is carried by Work Together: layout/element fields in `scorebug.json`, `.spl`, `.spd`, `.spg` `Design` and the `design` section; venue canvases and venue data in `venue.json`, `.spg` `Venue` and the `venue` section. This rule is recorded in `AGENTS.md` section 6. Core tests now cover canvas mapping, canvas lookup/signature, nested crop clamping, `.spl`/`.spd`/`.spg` round-trips and the Work Together design/venue document round-trip.
- **Verification note.** See the build, test and release results reported for this change. The nested layout crop/transparent rendering, the canvas-mapped output, the Telestrator window and the new editor controls were not visually inspected; no LED processor or controller hardware was tested.

### Stage 2 fixes: Live Channel output, Telestrator toolbar and audience layout loop

- **Live Channel Open Output.** The Live Channel header has an **Open Output** button that opens a normal audience output window (`OutputWindow`) for the display being monitored (the selected channel's display, else the display picked in the output strip). The window is not owned by Live Channel, so it stays open when Live Channel closes.
- **Telestrator toolbar below the picture.** The audience/output window now has two rows: the picture (`PictureHost`, with the routed camera, clip drawing and ink layer) above, and the drawing toolbar in its own row below. Opening the pen, highlighter, shapes or other tools no longer covers any part of the display; the picture shrinks into the space above instead. With the tools closed the picture uses the full window as before.
- **Audience output no longer shows a false `LAYOUT LOOP`.** The live-layout loop guard in `ScorebugCanvasView` is now built fresh from the layout being drawn at each rebuild instead of keeping the layout id from when the view was created. A layout that embeds the layout that was previously on air (or the audience output after a published take or pinned layers changed) now shows the embedded layout instead of the `LAYOUT LOOP` placeholder.
- **Verification note.** See the build and test results reported for this change. The new toolbar row, the Live Channel button and the audience output fix were not visually inspected.

### Stage 2 venue show control: canvases, rundowns, game-day bridge, safety and redundancy

- **Venue Canvas desk.** `VenueCanvasWindow` (Control Room card 20) manages LED and ribbon canvases in `venue.json` (`VenueState.Canvases`): channel/display/layout binding, size, 0/90/180/270 rotation, pixel aspect, tiles and mapping (Fill/Fit/Tile/Crop). `VenueCanvasRules.Geometry` swaps the output on quarter turns, widens the corrected source for wide pixels, builds a tile per cabinet and marks 4K/8K/ribbon surfaces; **APPLY TO CHANNEL** writes the layout/display back to the matching venue channel.
- **Show Control rundown.** `ShowControlWindow` (card 21) edits cue lists (`VenueState.ShowLists`, active list id) with cues for layouts, media, live video, lighting, audio, venue devices, moments, wayfinding and timed waits. `ShowControlRunner` previews the standby cue and fires one-button GO; a cue becomes live only when its action succeeds, disabled cues are skipped, waits hold the rundown and advance on their timer.
- **Game-day data bridge.** `GameDayBridgeRuntime`/`GameDayBridgeWindow` (card 22) read scoreboard and shot clock lines from serial, TCP or UDP inputs (key/value, CSV, JSON or `GPIO <pin> <0|1>` formats) and feed snapshots into the normal hardware path (`HardwareService.Inject`), so live publishing follows; GPIO pins map to score, shot clock 24/14, clock toggle, period or horn actions (`GameDayBridgeRules`). `{{VENUE_TIMECODE}}` binds the chased venue clock, `{{SHOT_CLOCK}}` is on layouts and `GameDayBridgeRules.ScreenReadout` gives the timecode + shot clock line for every screen. The bridge starts with the show when enabled.
- **Safety and compliance.** `VenueSafetyWindow` (card 23) edits the league profile checklist (Generic/NFL/CFB/NBA/MLB templates via `LeagueRuleProfiles`), the go-live gate that blocks a board until required rules are checked, the safe fallback layout/text and card on every enabled channel, the emergency fire/release buttons, and sponsor rotation limits (hourly seconds cap and minimum gap). `VenueEngine` holds a sponsor item over its limit with a `held by sponsor limit` proof line; held zero-second lines do not reset the gap.
- **Venue redundancy.** `VenueRedundancyRuntime`/`VenueRedundancyWindow` (card 24) monitor playback-machine heartbeats, venue channel output and LED processor TCP reachability, apply automatic channel failover to the healthy backup (`VenueRedundancyRules`), and build/verify an offline content cache (`VenueOfflineCacheRules`: show export, manifest and copied playlist media). The monitor ticks every second with the main window.
- **Verification note.** Desktop Debug and UiSmoke builds and the core test suite passed (new tests cover canvas geometry/tiling/persistence, the rundown runner, bridge parsers/GPIO/screen tokens, checklist gate/fallback/sponsor limits, failover/processor health and offline cache build/verify). The five new windows and layouts were not visually inspected; serial/TCP/UDP listeners, GPIO contacts, LED processors, playback machines and live failover were not tested with real hardware. Canvas geometry (size, rotation, pixel aspect, tiles and mapping) is preview-only and is not yet applied to the real output picture (see `docs/broadcast-roadmap.md` Stage 2 follow-up).

### Down conversions, play editing, replay/camera source tools and correct camera proportions

- **3rd and 4th down conversions.** Football team stats now show **3rd down conversions** and **4th down conversions** with each team's fraction and percentage (e.g. `2/5 (40.0%)`). A play with that down is an attempt; it converts when it gains the distance to go or is a `>=N` new-series play. Changing possession on 4th down records no 4th-down play, so it is not counted as a try.
- **New-series plays.** Pressing **New Series** while Auto is on records one play for the previous down and distance with `YardsAtLeast` (`>=8 yds`, shown with `>=` in the play list and description). A down line of `& Inches` uses one yard less (`10` yards to go → `>=9 yds`). Auto off records nothing.
- **Add and edit plays.** **Add Play** works while Auto is on or off. The dialog clock is **MM:SS** (not seconds). Every play row (auto and manual) has **EDIT**, which opens the same dialog prefilled and saves through `GameEngine.UpdateGamePlay`; edits reverse the old score/timeline entry and reapply the edited one, adjust team play counts, and keep the play's Id, sequence and recorded time. Undo restores an edited play.
- **Calculated stats in Player Data +.** Display Studio's **PLAYER DATA +** and the element's PLAYER DATA field picker now list derived rows (marked `calculated`) for the sport, stored as `{{PLAYER:HOME:calc:Completion %}}` style tokens; `PlayerFields.Read`, `PlayerFields.All`, `SelectedPlayer.Field` and `ScoreboardTemplates.Bind` accept the `calc:` prefix and the game's sport.
- **Replay Switch sources.** Each source tile has **↑**, **↓** and **×** buttons: reorder sources (saved as `SourceOrder`), remove a source (custom Feed Manager sources are deleted from `feed-manager.json`; built-ins, feeds and library sources are hidden by name in `HiddenSources` saved with the desk/shared desk). **＋ ADD SOURCE** has a **Feed / source** mode that adds an existing Feed Manager feed/source when it resolves to a replay camera (`AddReplaySourceFromFeed`).
- **Replay source and fill proportions.** Source tile pictures and fill card previews draw the camera on a fixed 16:9 canvas inside a Viewbox with `Stretch=Uniform`, so cameras are uncropped and keep their real proportions.
- **Camera Switch sources and fill cards.** Each camera tile has a **×** remove button that clears the camera's slots and stores it in `UserPreferences.CameraWallHidden` so it is not auto-placed again; **RESTORE HIDDEN** brings removed cameras back. Each fill card now carries its own **SOURCE / FEED** destination dropdown plus **TAKE**, **CUT** and **CLEAR** buttons. `CameraWallHidden` is copied and normalized with preferences (not yet synced by Work Together).
- **Console value boxes.** Down, To Go, Ball On, Custom Values, sport counter values and the clock boxes (including Play Clock) now sit directly on the card instead of in a darker input box: `ThemeManager.KeepBackground` keeps their transparent background while the theme still sets their text color and border.
- **Verification note.** Desktop Debug and UiSmoke builds and the core test suite passed (including new tests for 3rd/4th down conversions, 4th-down possession change, new-series `>=` and inches plays, play editing and calculated-stat bindings). The new UI controls, proportions, source dialogs and layouts were not visually inspected; hardware and live cameras were not tested.

### Game stats tab, replay source creation, timeout gap sizing and Stage 1 completion

- **Broadcast Core timecode.** The venue timecode readout drops the extra leading zero from three-digit frame fields (`:005` → `:05`) while core 240 fps formatting stays `:000`–`:239`.
- **Replay Switch sources.** Added **＋ ADD SOURCE** to the source wall header; it creates or updates a Feed Manager camera source (`cam:N`) in `feed-manager.json` so the new replay source persists and appears in the wall and destination pickers.
- **Timeout bar gap.** Increasing `IconGap` now widens (or heightens, when vertical) the timeout element to preserve bar size instead of shrinking the bars; desktop render, HTML export and editor share `TimeoutBarLayout`, and manual resizing still works.
- **Game stats tab.** The Stats desk has a new **GAME** tab beside **VISITORS** and **HOME** with current drive, plays, time of possession, score timeline, an Auto ON/OFF switch, manual Add Play entry (yards, air yards, yards after catch, passer/receiver/rusher, scoring options by sport), removal of plays/scores, and calculated team/player stats from recorded plays. Game analytics and history save with the game; auto tracking counts down/distance plays, switches possession drives, and Undo removes scores/timeline entries while possession time keeps running.
- **Player calculated stats.** The roster player sheet gains a **CALCULATED** section (completion %, yards per attempt/catch/carry, passer rating, average YAC, sport-specific shooting/save/etc. formulas). The football preset adds **Yards after catch** and **Field goal attempts**.
- **Stage 1 gaps closed.** FPS-aware LTC parsing up to 240 fps and drop-frame timecode fixes (LTC and MTC), chase clock fps alignment, videoboard latency gated on active videoboard/program output with render-proxy labels, and a frame-clock distribution status line (software reference/status only, no hardware pulse output). Hardware genlock/black-burst and live camera/timecode/controller tests remain open.
- **Verification note.** Desktop and UiSmoke builds and core tests passed. The new Game tab, Add Play dialog, Replay Switch dialog and timeout editor were not visually inspected; hardware was not tested.

### Replay bottom fills, Camera Switch spacing and Broadcast Core fixes

- **Replay Switch layout.** The fill cards are pinned at the bottom of the window, and the source wall takes the free space above with two full star-sized rows of eight source tiles so both rows fit without clipping.
- **Camera Switch spacing.** The **FILLS** strip sits lower with extra margin and clipped camera-wall bounds, so it does not clip with the camera tiles.
- **Broadcast Core.** Timecode now updates on its own 50 ms timer that only changes the timecode text; the heavier lists refresh every 1500 ms. The Replay Controller Profile picker shows the readable profile name instead of `Scoreboard.Core.ReplayControllerProfile`. Both timers stop on close.
- **Verification note.** Desktop and UiSmoke builds passed. The new layouts, timecode smoothness and profile picker text were not visually tested.

### Replay source pages, direct destinations, timeout gaps and T-bar fix

- **Replay Switch sources.** The wall is now a fixed 4×2 page of 8 tiles that always fits above the fill cards, so thumbnails no longer clip into the background. Source pages are separate from fill pages (prev/next + PAGE n / count), save as `SourcePage` in `replay-switch.json` and shared desk state, and stay put when fill pages change.
- **Direct destinations.** Camera Switch lists raw capture cameras (live previews, 8 per page, migrated slots) and each fill picks a direct source or Feed Manager feed destination. Replay Switch fill pickers also list sources and feeds directly; the indirect Default/assigned-source row is gone. Regular feeds use their feed name, master feeds drive MASTER A/B, GLOBAL stays GLOBAL, and PGM feeds are excluded from Camera Switch destinations. Take/Cut, copy/paste and saved desk state use the direct destination; camera routing still drives displays/channels without replacing the chosen destination.
- **Timeout gap in pixels.** `ScorebugElement.IconGap` (0 = old automatic gap) sets the space between timeout bars/dots; Display Studio/Editor offers **Gap between timeout bars (px · 0 = auto)**, and the desktop render and HTML export use the same clamped px gap.
- **T-bar crossfade.** The switcher T-bar now reads Live Switch's shared preview display/layout, blends only canvases drawing that display's live layout, and on completion publishes the Live Switch preview layout on that display as a direct Cut while making the old live layout the new Live Switch preview. Other displays no longer fade, and the previous layout stays on air.
- **Cleanup.** Removed the top-row hardware icon beside **Save Game** and deleted the old `docs/roadmap.md` (kept `docs/broadcast-roadmap.md`).
- **Verification note.** Builds and core tests passed. The UI, camera hardware, thumbnails, timeout rendering, T-bar crossfade and release artifacts were not visually or physically tested.

### Source-driven Live Clips / Camera Switch / Replay Switch, on-air images and Multiview replay timecode

- **Live Clips lists sources.** The disk clip wall is replaced by Feed Manager source tiles (built-ins, feeds, custom sources, library/route/layout sources); a tile loads the media or camera assigned to that source, and empty sources remain visible. A fill's SOURCE dropdown defaults to the assigned source; changing it off Default overrides the take's source. Master feeds map to MASTER A/B and GLOBAL still plays in every ordinary source. The DRAW, STILL… and EXPORT ANNOTATED controls are removed.
- **Camera Switch and Replay Switch take sources.** Their walls list Feed Manager sources instead of raw capture cameras, resolving source → assigned camera/media (or replay camera) and preserving camera routing for camera-backed sources. Both fill source pickers default to the assigned source and override on any other pick (including GLOBAL/master feeds). Replay Switch shows two rows of source tiles at a time in a fixed-height scrolling viewport and uses a two-column fill card. Camera Switch refreshes sources when activated.
- **Images in the Media tab.** Import accepts PNG, JPG/JPEG, GIF, WebP and BMP. Images put on air show as an opaque full-frame image above layout artwork until stopped, cleared, returned live or replaced by another cue; audio can keep playing underneath.
- **Replay Switch Return to Live and Auto Clip.** RETURN TO LIVE now finishes the Auto Clip while the on-air moment is valid, returns the programme live, clears the fill's scrub lock/preview decoder and refreshes the rewind windows while keeping the loaded source, camera, rewind point, output source, speed, transition and loop. Auto Clip anchors its start to the take's recorded frame and tracks the fixed replay buffer, so pauses/ending no longer stretch the clip while the camera keeps recording; CLEAR, RETURN TO LIVE, replacement takes, toggle-off and close finish the clip.
- **Multiview border box and text tile replay timecode.** The border px box commits on lost keyboard focus; Enter commits and leaves to Done, Escape restores and leaves, Tab commits and traverses. A text tile can now follow a chosen Replay Switch fill (`TextReplayFill`, -1 = live clock, A–L = fills 0–11) through a **TIMECODE FROM** picker; it shows that fill's recorded moment/frame rate (placeholder with no footage) and persists through preferences, wall JSON, `.spml` and the browser wall (`replayFills`). Browser formatting uses local time and is approximate; desktop Multiview is authoritative.
- **Verification note.** Build, core tests and `.spml` round-trip tests passed. UI, live camera, Auto Clip recording/export and the browser wall were not visually or physically tested.

### Broadcast Core Stage 1: genlock, latency budgets, redundant recording and replay controllers

- **Research note.** Live web lookup was unavailable again. The vendor replay-controller profiles (EVS LSM-VIA, Evertz DreamCatcher, Sony PWS-4500, Grass Valley K2) are mapping templates based on established broadcast knowledge, not verified against current vendor manuals. The window, live camera mirror recording, replay capture and controller hardware were not visually or physically tested.
- **Broadcast Core window and Control Room card.** A new **BROADCAST CORE** card in Control Room opens a themed window with four sections: **Reference clock & genlock** (venue timecode, timecode source/chase state, editable genlock source, drift warn/alarm thresholds, camera clock readings and drift alarms), **Latency budget** (camera → replay, replay → PGM, PGM → stream and PGM → videoboard budgets with live readings), **Redundant recording paths** (primary and mirror status per camera with a Settings button) and **Replay controllers** (profile picker, button map, connected devices and mapping validation). Settings save in the venue's `BroadcastSettings`; the card shows a live camera/genlock/budget summary. Latency readings come from live capture age and the last graphics frame render time; hops with no sensor show **NOT MEASURED** rather than a guessed value. The window was not visually inspected.
- **Genlock drift and latency budget rules.** New `src/Scoreboard.Core/BroadcastCore.cs` adds `BroadcastClockRules` (`GenlockState` Locked/Warning/Unlocked, drift from each camera's newest frame plus its capture clock offset, warnings for drift over the threshold or frame rate off target), `BroadcastLatencyRules` (Pass/Warn/Fail/Unknown against a budget) and persisted `BroadcastSettings` fields `DriftWarnMs` (default 10), `DriftAlarmMs` (40), `LatencyBudgetCameraToReplayMs` (120), `LatencyBudgetReplayToPgmMs` (80), `LatencyBudgetPgmToStreamMs` (1000) and `LatencyBudgetPgmToVideoboardMs` (120), normalized and copied with the venue. Core tests cover the rules and settings round trip.
- **Redundant camera recording path.** Camera Settings gains **Mirror recording** and a backup folder (default `CameraClipsBackup`); each recorded segment writes a second, video-only MJPEG AVI to the backup folder while the primary clip keeps recording. A mirror folder or writer failure is reported as a mirror error and never stops the primary recording; abandoning a segment deletes its partial backup and completed backups stay. The Broadcast Core window shows primary/mirror status and the error for each camera. Mirror recording was not tested with live cameras.
- **Auto Clip pause/scrub capture.** Replay Switch Auto Clip now tracks the spans that actually went on air: a pause holds the last frame without extending the span, a forward or backward scrub starts a new span, and spans are snapped to recorded camera frames. A single continuous span keeps the existing exporter and audio sidecar; a clip with pauses or scrubs joins its on-air spans in played order into one AVI (`ReplayRangeExport`, video-only) and reports the span count. The pause/scrub path was not recorded with live cameras.
- **Vendor replay-controller profiles and validation.** `ReplayControllerInput` gains selectable profiles saved as `ProfileId` in `replay-controller.json`: Generic USB HID, EVS LSM-VIA, Evertz DreamCatcher, Sony PWS-4500 and Grass Valley K2 (templates to verify against each controller manual). Profile button tables are 1-based and map to USB HID buttons; new actions **Loop**, **Go To TC**, **Slower**, **Faster** and **Speed 1×** are handled by Replay Switch. Validation checks profile fields, button range 1–64, required actions (Play/Pause, Take, Clear, Frame Back/Forward), optional actions/axis and warns when connected controller names do not match the selected vendor. No controller hardware was tested.

### Replay Switch Go To TC, broadcast desk tools and macro automation

- **Research note.** Live web lookup failed again in this chat. The feature list below comes from common broadcast replay/switcher and macro software patterns (Go To TC, frame stepping, loop, live edge, fill copy/paste, macro triggers and macro keybinds) from established knowledge; vendor-specific claims were not verified online. The checklist was implemented as 12+ features; the UI and camera paths were not visually or physically tested.
- **Replay Switch Go To TC and recent timecodes.** A new GO TO TC box jumps the target fill to a typed `HH:MM:SS:FF` timecode (up to `:239` at 240 fps) or to a seconds-back value such as `12.5`, with frame and recording-window checks. Successful entries save as the last 6 recent timecodes in `replay-switch.json`. `T` focuses the box; Enter applies.
- **Replay Switch frame step.** Buttons and `,` / `.` step the target fill one frame back or forward.
- **Replay Switch speed steps.** `[` and `]` change replay speed in 0.25× steps (clamped 0.1–2.0×), and `0` resets it to 1×; the chosen speed stays saved on the fill.
- **Per-fill replay loop.** Each fill has a LOOP toggle (`L`) saved with the desk; when a taken fill loops and reaches the live edge, it seeks back to its rewind start and keeps rolling.
- **Jump to live edge.** A LIVE EDGE button and `End` key jump the target fill back to 0.0 s behind live.
- **Fill copy and paste.** COPY/PASTE copies a fill's camera, rewind point, speed, source tag, transition, loop and scrub state to another fill, refusing an on-air or previewing fill.
- **Replay Switch take starts macro transition triggers.** An on-air Replay Switch take reports its chosen transition through `MacroTriggerBus.NotifyTransition`, so automation can react to replay transitions too.
- **Macro Automation section on the Show window editor.** The macro editor has an AUTOMATION section with an enable/pause checkbox and up to 12 saved triggers. A camera trigger runs the macro when a chosen camera (or any camera) is taken on a chosen feed, source or PGM (or any output); a transition trigger runs it when a transition is used, including layout takes and Replay Switch hand-overs. The editor saves triggers with the macro in the show file; `MacroAutomation` matches live events, avoids recursive or duplicate runs, and shows `AUTO MACRO · …` status. Show window `F2` (or Show editor) toggles the editor. The section and automatic firing were not visually tested with cameras.
- **Display-layout macro step.** A Switch Layout macro step now picks a specific display and a layout on that display (or Automatic to follow the layout's owning display). Running the macro switches that display to the chosen layout with the layout's normal transition; older macros keep working.
- **Keybinds that run macros.** Saved macros appear under **Macros** in the Keybinds window as `Run macro · name`, and assigning a key runs that macro from the console. Remote keybinds get the same macro ids.
- **New Replay Switch default keybinds, migrated once.** Go To TC (`T`), frame back/forward (`,` / `.`), loop (`L`), live edge (`End`), slower/faster (`[` / `]`) and speed 1× (`0`) join the Replay Switch keybind list. Existing `keybinds.json` files gain these defaults once without overwriting custom keys or later clears.
- **Macro board search and duplicate.** A FIND box filters macros by name, and Duplicate (button or right-click menu) copies a macro with its steps and automation triggers to the next free cell on the page.

### High-frame-rate timecode, Feed Manager, Multiview borders, replay auto-clip and broadcast roadmap

- **High-frame-rate timecode up to 240 fps.** Venue timecode now accepts up to 240 fps and prints a three-digit frame field above 99 fps (`HH:MM:SS:FFF`). Frames stay zero-based, so 240 fps runs `:000` to `:239` and rolls over at the next second. Replay clip timecode uses the clip's own rate up to 240 fps. The formatting was checked by core tests; the desk was not visually inspected.
- **Control Room Feed Manager and sources replace tags.** A new **FEED MANAGER** card opens a themed Feed Manager window. It creates and names **Master feeds** (MASTER A, MASTER B, and custom master names), **Regular feeds** and **PGM buses**, lists every source from the media library, layouts and camera routes, lets clips be assigned to sources, and can send a feed or source to PGM. Built-in MASTER A, MASTER B and PGM 1 are created on first load; data saves in `feed-manager.json`. User-facing "tag" wording across media, replay, camera route, automation, speaker routing and scorebug controls is now **source** or **feed**; internal compatibility fields and APIs keep their old names so existing shows load. The window was not visually inspected.
- **Adjustable Multiview tile borders.** Multiview has border controls for **thickness (0–64 px)**, a **border color** picker with theme reset, and an optional **photo behind all tiles** that shows through the gaps. Settings persist in `preferences.json`, wall state, shared wall JSON and `.spml` (nullable fields so older files keep the wall's current border). The browser `/multiview` wall applies the same gap, color or photo. The controls and wall were not visually inspected.
- **Replay Switch Auto Clip.** A new **AUTO CLIP** toggle in Replay Switch records each replay from the frame it goes on air until it is cleared, returned to live, replaced by another replay, the toggle is turned off, or the desk closes. The clip exports in the background to `ReplayAutoClips` as an AVI and joins the media library in the Replays folder with the `REPLAY` and `AUTO CLIP` source labels. The clip covers the recording range between on-air start and off-air; it does not capture pauses or scrubs frame by frame. The toggle and export were not tested with live cameras.
- **Broadcast technology roadmap.** `docs/broadcast-roadmap.md` records research-based plans for NFL, college football, NBA and MLB broadcast and venue workflows in 3 massive stages: Broadcast Core, Venue Show Control and LED Videoboards, and League Operations, Officiating, Data and Remote Production. Live web access was unavailable while writing it; sources and claims are marked for verification before procurement.
- **Vocabulary corrections.** Broadcast programme bus is **PGM**, not "PRGM"; the former routing "tags" are **sources**, and grouped named outputs (MASTER A/B, etc.) are **feeds**. Standard timecode uses frames `0..fps-1`, so 240 fps tops out at `:239`, not `:240`.

### Replay switch hand-overs, linked Live Switch takes, desk timecode boxes and hardware access

- **Replay Switch cut, transition and video hand-overs.** Every Replay Switch fill can now pick a built-in transition, the camera's own switch, or a saved video transition/video animation, and TAKE sends that exact hand-over to the preview and the audience. Video hand-overs honor their mark in, cut beat and chroma keys; CUT always makes a hard cut and clears any earlier switch video or overlay. Replay Booth offers the same cross fade, door, flip and wipe choices, camera switch video cues now also carry their mark in, cut beat and keys to the audience, and a new take clears an overlay that was still running. The behavior was checked by build and core tests only; the replay desk, cameras and video files were not visually or physically tested.
- **Live Switch display picker and linked layout takes.** Live Switch's SWITCH card now says **Display to switch** and keeps the operator's chosen display across shared preview and catalog refreshes. Taking a layout whose link points at a layout on another display now publishes the linked layout with the same take and the same transition (link chains are visited once, and the rehearsal hold blocks the whole pair), so one TAKE changes both screens together. The picker and linked takes were not visually inspected.
- **Timecode boxes at the top of the switch desks.** Replay Switch, Camera Switch and Live Switch now show a dedicated TIMECODE box at the top of the window. Replay Switch shows the target fill's replay timecode and where that fill sits (no camera, live, scrubbed back or on air); Live Switch shows the on-air replay's timecode while a replay is on air, otherwise the live venue timecode; Camera Switch shows the current venue timecode. The boxes were not visually inspected.
- **Hardware from the Production Switcher and themed Hardware window.** The Production Switcher header now has a **🕹 Hardware** button that opens the scoreboard controller Hardware window, beside the existing main toolbar button. HardwareWindow uses the operator theme brushes for its background, panels, fields, labels and log, so it follows the selected theme instead of staying navy. The button and light theme were not visually inspected.

### Replay timecodes, Content Studio teams, replay switch, GIF, MASTER layers and transitions

- **Replay timecodes are HH:MM:SS:FF at the clip's frame rate.** Replay Switch fill timecodes and Multiview replay timecode plates now use the recorded clip's frame rate (60 fps frame 51 prints `HH:MM:SS:51`, not hundredths), and a shorter format still prints the shorter clock. The Replay Booth readout already counts whole frames. The formatting was checked by core tests; the desk plates were not visually inspected.
- **Saved teams and score updates in Content Studio.** Content Studio has a new TEAMS library (name, abbreviation, mascot, record, primary and secondary colors, logo) saved in `teams.json`, with imported logos copied into the `TeamLogos` folder so they survive a moved original. A new TEAM SCORE UPDATE builder uses any two saved teams, their colors and logos, scores, status and headline to make a standalone literal layout for a game that is not open, with ADD TO DISPLAY and PUBLISH. Saved teams also travel in content packs. The new panels were not visually inspected.
- **USB gamepad and joystick replay control.** A shared USB HID reader drives the Replay Booth (with a GAMEPAD toggle and device status) and the Replay Switch desk: buttons cover play/pause, return to live, frame and field steps, mark IN/OUT, mark jumps, previous/next camera, take, clear and 5-second steps; centered axes jog/scrub and triggers rewind or fast-forward. The production switcher gains a `generic-hid-replay` profile with the new replay commands (play/pause, return to live, frame/field steps, marks, camera stepping, take, clear and a signed jog axis), and HID axes can be learned as continuous controls. No real gamepad, joystick or HID device was available, so this hardware path was not tested.
- **Replay Switch fills, live camera and clearing.** A fill loaded with a camera now follows that live camera until its scrub bar is touched, then holds the scrubbed replay until the fill is cleared or taken; loading another camera into an occupied fill replaces the old camera and starts the new live feed properly. Every fill has a CLEAR FILL button and `ClearFill`/`ClearTargetFill` commands, and the header CLEAR still returns the programme to the published layout. The new fill behavior was not visually inspected.
- **Animated GIF images work with IMAGE +.** IMAGE + accepts GIF files and copies them into the Images folder; images, team logos, brand logos and custom icons that are GIFs play their frames (with disposal and transparency handling) in the studio, preview and audience output, and a single-frame or damaged GIF falls back to a still image. The animation was not visually inspected.
- **Layout hand-overs leave MASTER A/B alone, and MASTER A to B holds the old picture.** MASTER A/B full-frame video now sits on its own layer outside the layout artwork canvas, so layout transitions move or fade only the layout artwork and never the master video. Switching MASTER A to MASTER B keeps the outgoing master picture over the cut until the incoming surface has a decoded frame, removing the black gap. The layering and picture hold were not visually inspected.
- **New layout, camera and Replay Switch transitions.** Cross fade, door opening, door closing, flip and wipe are available for layout hand-overs, camera switches and Replay Switch takes, beside the existing cut, fade, slide and zoom. Camera transitions cut the outgoing still into door leaves, flip or wipe it, and settle on the incoming picture. The new transitions were not visually inspected.

### Studio editing, output layering, macros, console and ad log

- **Grass Valley K-Frame / X-Frame / XP-Frame over CPL.** The production switcher's INPUTS row gains a third native device, **Grass Valley K-Frame (CPL)** (TCP 5000, V16+/V18 session framing), beside ATEM and GVG-100. It authenticates, selects suite 1, subscribes to source names (0x0210/0x020b), macro catalog (0x0208) and macro status (0x0234), AUX buses and M/E and keyer crosspoints, and raises learnable controls `kframe:bus:<bus>:<source>` (for example `kframe:bus:PGM-A:3`), `kframe:pgm:<source>`, `kframe:key:<engine>-K<n>:<source>`, `kframe:aux:<n>:<source>` and `kframe:macro:<n>`. A new **Grass Valley · Karrera frame (CPL)** profile binds its source buttons, CUT/AUTO, PM keys and E-MEM keys to frame commands; new binding commands send crosspoints (source plus bus/keyer such as `PGM-A` or `ME1-K2`), CUT/AUTO, macro play/stop, AUX routing, E-MEM recall and panel memory recall. The binding editor shows the frame's own source and macro names once connected, and K-Frame crosspoint buttons without an LED label show the frame's source name on their plate. The protocol uses the MIT `companion-module-grassvalley-kframe` reference; the V14 UDP fallback is not used, and no real K-Frame hardware was available, so the connection and commands were not tested on a frame and the new controls were not visually inspected.
- **Fill timecodes in the switch desks, synced to the venue timecode.** Replay Switch fill cards show the venue timecode of the current replay frame under the tag, or the current venue timecode when no camera is selected (or nothing is recorded); Camera Switch fill cards and their `OUTPUT TAG` pickers show the current venue timecode (also when no camera is loaded); Live Switch Multiview layout tiles show a timecode line under the layout tag — the venue timecode of the on-air replay frame while a replay is on air, otherwise the current venue timecode. All readouts use the venue's timecode settings: the running venue `TimecodeClock` (MTC/LTC/wall clock in its zone and offset, formatted in venue frames `HH:MM:SS:FF`), shifted back to the recording moment for replay frames; when the venue clock is off or waiting, the venue zone's real-world clock with its offset is used. A 50 ms timer in each window updates only the changed timecode text block, so it does not repaint the desk or rebuild controls. The new lines were not visually inspected.
- **Multiview timecode text tiles and synced replay fill timecodes.** A Multiview text tile can now show the live time of day instead of custom words (**Show timecode**, with a format picker: full `HH:MM:SS:TT`, `HH:MM:SS`, `HH:MM` or the 12-hour forms), and `{{TIMECODE}}` inside custom text prints the timecode; bottom-banner strips and the browser wall do the same. Replay Switch fill tiles have **Show replay timecode**: a timecode plate shows the real clock time of the moment the fill has backed up to (following the fill's replay position or the on-air replay), so every camera angle at the same moment shows the same timecode for comparing angles. A fill with no recording shows a placeholder. The settings save in preferences, wall JSON and `.spml`. The new controls and plates were not visually inspected.
- **Loupedeck extras and Stream Deck + support.** Loupedeck panels on old 0.1.x network firmware now connect over their WebSocket (found automatically on a `100.127.x.2` USB network adapter, or from an optional network address in the console's INPUTS row). Connected Loupedeck panels take a screen brightness option (0–100%) and pulse the vibration motor when a button is pressed if **Loupedeck vibration** is on; the CT wheel's round screen now shows its touch label in the wheel's own pixel order, and a profile control is added for the CT wheel touch zone (`loup:touch:15` on CT V1, `loup:touch:16` on CT V2). Stream Deck + (Plus) panels now report dial turns (`deck:dial:<n>:cw`/`:ccw`), dial presses (`deck:dial:<n>:push`) and touch strip taps (`deck:touch:1-4`), and the touch strip shows the four zone LED labels; a new `stream-deck-plus` profile maps keys 1–8, the four dials and the touch strip. Panels made only for their own hardware switcher (Blackmagic Advanced Panel, Ross and Sony panels) are not supported and were skipped. None of this hardware output was tested on a real device, and the new console controls were not visually inspected.
- **Independent Multiview windows, complete `.spml` and side-by-side bottom text.** Opening several Multiview windows no longer mirrors them: each window keeps its own tiles and column choice, and editing or importing in one window (including `.spml` import/export) never changes the others. `.spml` now also saves text tiles, every tile's size and the wall's column preset, and applies them to the window that imports the file. Several text tiles docked to the bottom now sit side by side in tile-list order (the higher tile is first), and when the wall has fewer columns than bottom text tiles the extra ones wrap onto the next row below; the browser wall matches this. The layouts were not visually inspected.
- **More USB surfaces: full Loupedeck, generic HID panels and keyboard button boxes.** Loupedeck and Razer Stream Controller support now includes touch zones (`loup:touch:<n>`), dial turns (`loup:dial:<n>:cw`/`:ccw`), touch-screen labels drawn in a built-in 5×7 font, and a `loupedeck-live` profile that maps buttons, touch zones and dial 1. Generic USB HID button boxes, foot pedals, gamepads and joystick-style switcher panels now work with a **USB HID panels** toggle and a `generic-hid` profile (buttons `hid:btn:<n>`, axes `hid:axis:<n>`). Keyboard-class button panels such as X-Keys boxes and macro pads work from any ScorePlus window in front through **Global keys** (bound `key:` controls; keys typed in other apps and text fields are ignored, and keys are never swallowed). None of this hardware output was tested on a real device.
- **Multiview text tile color chooser and font names.** The text tile editor's color and background hex code boxes are replaced by a color swatch button that opens the app color chooser (quick swatches and reset stay). The font dropdown now lists font names (imported fonts marked `· imported`) instead of file paths, and imported fonts apply and save correctly; the browser wall uses the font family name.
- **MIDI pad lights and Loupedeck panels.** MIDI consoles now get pad/button LED feedback: active controls (the staged preview camera and layout, and the camera and layout on air) light up and the rest go dark, driven by **MIDI lights** and its **Lights out** picker in the console (Launchpad lights the live source red and preview amber; APC Mini, nanoKONTROL, X-Touch and generic boards use note-on/CC on-off). Loupedeck Live, Live S, CT and Razer Stream Controller panels are driven directly over USB (no vendor software): buttons become `loup:btn:<n>` controls, a `loupedeck-live` profile maps buttons 1–14, and the RGB button LEDs light for the active cameras; toggle **Loupedeck USB** in the console. Touch screens, dial turns and the Stream Controller X LEDs are not supported. None of the LED or Loupedeck output was tested on real devices.
- **Work Together shares the clip playhead.** An on-air file clip now sends its playback position with the shared media cue, and other machines seek to the same point, so a clip taken on air stays together instead of each machine playing from its own start. Peer-driven seeks do not echo back as new positions.
- **LED labels reach the physical console.** A binding's LED label is now sent to connected hardware as well as shown on the on-screen plates and the **LED labels to hardware** checkbox (on by default) controls it. Line-protocol clients and a serial panel receive `LABEL <controlId> <text>` lines (sent on start, when a label changes, and when a client connects); an ATEM switcher receives the label as the input source long and short name for each `input-<n>` binding. An empty LED label sends the profile control label.
- **MIDI LCD strips and direct Stream Deck support.** The console's INPUTS row has **MIDI labels** with an output device picker and a format picker (Auto / X-Touch Xctl / Mackie MCU): the LED labels of the first eight controls are written to X-Touch/X-Touch Extender or Mackie MCU LCD strips over MIDI SysEx, saved in `production-switcher.json`. Connected Elgato Stream Deck panels are driven directly over USB HID (**Stream Deck USB**, on by default) with no Stream Deck software: key presses become `deck:key:<n>` controls (a `stream-deck-usb` profile maps keys 1–15), the key screens show each binding's LED label, and Original/MK.2/Mini/XL/Plus/Neo models are recognised. Native ATEM now also raises learnable controls for key on-air (`atem:key:<me>:<keyer>`), downstream keys (`atem:dsk:<n>`), fade to black (`atem:ftb`), transition preview (`atem:trpreview:<me>`) and transitions in progress (`atem:intransition:<me>`); Grass Valley enables status updates and reports program/preset crosspoints and the T-bar lever (`gv:tbar`). Hardware, Stream Deck image orientation and the Grass Valley status bytes were not tested on real devices.
- **Taking one master takes the other off video.** On a display with **MASTER A/B fills this display's whole screen** on, only the newest cued master channel stays on video: taking MASTER A removes MASTER B from the display, and the other way round. With the toggle off, both masters stay on air and show in layout video boxes tagged MASTER A and MASTER B.
- **Native network switcher input and CC fader sweeps.** The production switcher can connect to a Blackmagic ATEM (UDP 9910) or a Grass Valley switcher (GVG-100 editor protocol, TCP 12345) and turns its program/preview/T-bar changes into learnable controls (`atem:prog:<n>`, `atem:prev:<n>`, `atem:tbar`, `gv:prog:<n>`, `gv:prev:<n>`) set in the console's INPUTS row. Learned MIDI CC faders now act as faders with no profile entry, and raw CC values 0..127 scale correctly for sweeps; the binding editor shows **Sweep max** and **Continuous sweep** for faders and learned CC controls. New bindings: **Step replay back** (each press moves the Replay Switch fill 5 s further back by default; 2 presses = 10 s, 4 presses = 20 s), **Replay camera** (load a camera into a Replay Switch fill A–L), **Camera Switch camera** (load a camera into a Camera Switch fill A–L) and **Change layout state** (take a saved layout state, optional layout). Native hardware protocols were not tested on real devices.
- **Fill pages open with `+`, up to 12 fills (A–L).** Live Clips, Camera Switch and Replay Switch now start with only A/B shown; a `+` button opens C/D, then E/F, G/H, I/J and K/L, capped at 12 fills and 6 pages. Every fill keeps its own clip/camera/replay cue, picture, tag and take/clear, and the new pages sync live through Work Together (`WindowSync` carries Live Clips, Camera Switch and Replay Switch fill state). Camera Switch output tags extend to I–L.
- **Individual fill previews in Multiview.** Multiview can now show any fill A–L of Live Clips, Replay Switch and Camera Switch as its own live tile, so the wall shows exactly what each fill is preparing before a physical console takes it.
- **Program preview follows the selected display.** The main preview now redraws with the display picked in the preview selector, so a display with **MASTER A/B fills this display's whole screen** off no longer shows full-frame master video in the preview; the preview uses real staged values and the audience monitor follows the same display change.
- **Live Clips STOP/CLEAR now stops the clip.** Stopping or clearing a fill that is on air stops its clip from the programme (and the header CLEAR stops a normal clip as well as a replay), so the audience returns to the published layout instead of staying on the clip's last frame.
- **States panel click multi-select and changed-only state transitions.** Clicking a state chip toggles it into or out of a multi-selection (Main and saved states, accent border and `✓`); edits then save into every selected state, each keeping its own hand-over and sound, with no Shift key needed. A state take now animates only the elements that actually differ between the two looks, so an unchanged background or plate stays still when only text changes.
- **All MIDI inputs and a device picker.** The production switcher opens every MIDI input device (not only device 0), reports how many opened by name, and the console has a MIDI device picker (All inputs or one device) saved in `production-switcher.json`.
- **T-bar crossfade and live/preview swap.** A fader or T-bar bound to a layout take blends the live and staged preview layouts while the transition is Fade (both layouts visible through the lever), and at the top the take completes and the previously live layout becomes the preview.
- **Switcher Stream Start/Stop wired.** Switcher bindings for Stream Start and Stream Stop now start and stop the configured provider push through Stream Studio instead of reporting "Stream not attached".
- **Multiview text background, font, bottom banner and drag order.** Text tiles have a custom background color and font family, and a **Show as a banner at the bottom of the multiview** option docks the text full-width along the bottom edge on desktop and the browser wall. Tile drag reorder is more reliable in the editor and on the main wall (drag threshold, clear before/after highlight, no stuck highlight, one move per drop).
- **Fill pages for Live Clips, Camera Switch and Replay Switch.** Each desk now has eight fills (A–H) shown two per page: page 1 is A/B, page 2 is C/D, and so on to G/H. Each fill keeps its own clip, camera or replay cue, picture, output tag and take/clear; changing page never takes anything to air.
- **12-hour timecode.** The timecode format picker now also offers `HH:MM:SS AM/PM`, `HH:MM AM/PM` and `HH:MM:SS:MS AM/PM` for 12-hour time with AM or PM.
- **Live Channel port 0 and Graphics Output frames.** Live Channel links no longer show port 0 before the stream starts; starting tries nearby free ports, and OPEN starts the stream first when needed. Graphics Output keeps its fill/key and programme output at a steadier frame rate without dropping change triggers, and decodes previews off the UI thread.
- **Exit closes every window.** Closing ScorePlus now closes Stream Studio even while a stream push is running, closes every other window, and ends the process. Before, a running push made Stream Studio hide instead of close, which cancelled the application shutdown and left ScorePlus in Task Manager. The exit now starts a watchdog thread before any window closes and terminates the process directly instead of calling `Environment.Exit` on the UI thread, where a blocked native finalizer left one thread in Task Manager.
- **Production switcher console.** A new **PRODUCTION SWITCHER** card in the Control Room opens a themed console with ready-made panels for Blackmagic Design (ATEM Mini, ATEM Extreme / Television Studio, ATEM Advanced), Grass Valley (Karrera / Kayenne, Lever, generic), Elgato Stream Deck, Behringer X-Touch Mini, Novation Launchpad, Korg nanoKONTROL, Akai APC Mini, Generic MIDI mixer and keyboard/on-screen profiles; any MIDI or line-protocol control can also be learned. Every button, T-bar/fader and encoder can be bound to cameras, layouts, transitions, macros, Update Output, talkback lines, lighting cues and blackout, venue device levels, moments, playlists, venue takeover and release, opening every Control Room window, playing clips and stopping media, with a specific target and a **Direct — skip preview** option per control. Bindings have an editable **LED label** (the LED/LCD display above each button, also called a source mnemonic) shown on the on-screen console's LED plates, and the console has a **SHOW BOARD** strip with every macro plus talkback, takeover, blackout and light buttons. The binding editor scrolls through every profile control and saved binding, with All/Bound/Unbound filters and search. Bindings save in `production-switcher.json`. Hardware input arrives from MIDI (via DeviceHub), a local TCP line-protocol port (default 8795) and a serial port.
- **Multiview tile order and text background.** Drag the `≡` grip on a Multiview editor card to reorder tiles (drop before or after another card), with `↑`/`↓` buttons as well. Text tiles now use a solid black background on desktop and the browser wall.
- **Per-display MASTER A/B screen fill.** Each display has a **MASTER A/B fills this display's whole screen** toggle in Display Studio. Off means clips tagged MASTER A or MASTER B no longer cover the full canvas; put a layout video box tagged MASTER A or MASTER B where they should show.
- **Multiview text tiles.** Multiview tiles can now be text: **+ Text tile**, or choose **TEXT · custom text** as a tile source, with multi-line text, color, size (0 fits the tile) and bold. Text tiles render centered on a contrast panel, save in preferences and `.spml` walls, and show on the browser `/multiview` wall too.
- **Display Studio copy/paste and undo/redo.** Ctrl+C, Ctrl+V, Ctrl+Z, Ctrl+Y (and Ctrl+Shift+Z) now work directly in the studio alongside the toolbar buttons, without stealing text-field clipboard shortcuts. Layout history now stays in step with state auto-saves so Undo/Redo restores the exact previous layout.
- **Shift multi-state editing.** Hold Shift while editing a layout in Display Studio and the edited look copies to Main and every saved state of that layout. Each state keeps its own hand-over and sound; normal edits without Shift still touch only the selected state.
- **Game clock final label per element.** The game clock element now has its own Final style: Always Final even with overtime, Final/OT, or Final/OT with overtime count (Final/2OT, Final/3OT and so on). The old preferences checkbox and `GameEngine.OvertimeFinalLabelEnabled` are removed.
- **Quarter format 1Q and Overtime.** A new quarter format prints 1Q, 2Q, 3Q and 4Q (overtime stays OT/2OT) in the element's period format picker. The Full quarter style (Quarter 1, Quarter 2) now prints Overtime/2Overtime in overtime; the element lowers it to Overtime when lowercase is on, and otherwise prints OVERTIME.
- **Conditional quarter style.** Layout conditionals have a Quarter Style action that changes one element's quarter style (Quarter 1, Q1, 1Q, number, 1st or game default) while the condition matches, and restores its own style when it clears.
- **Jump height for Spin flip only.** Layout Settings now shows the Jump height label, box and px only when the score animation uses the Spin flip/Jump flip preset, in both a rule row and the default score motion.
- **Working Other size preview.** The downscale preview now refreshes after the artwork and renders it to a real bitmap at the chosen resolution with high-quality scaling, in both directions (UPSCALE and DOWNSCALE), so 4K, QHD, 1080p, 720p, 480p and custom sizes show the actual target pixels instead of stale or identical pictures. The preview picture keeps the target's shape instead of being squeezed horizontally into a square.
- **Display size reaches every output.** Changing the display/layout size now changes the real pixel frame size in both directions, and the audience output window, stream push and telestrator window refit to the new size while open.
- **Multiview feed sources.** Multiview can show Clips Fill A and Fill B and Replay Preview Fill A and Fill B, with moving live clip/camera frames and replay previews.
- **Program preview before publish.** Multiview Program Preview and the Show page PREVIEW monitor show macro changes at once; one click on a Show page macro runs it and shows the change in preview even before Update Output sends it live.
- **Additive linked resize conditional.** Layout conditional Resize now adds or subtracts the width and height instead of setting them, and the new Linked option scales the other side to keep the element's proportions (a height change of -5 shrinks the width by the same ratio).
- **MASTER A/B behind artwork.** Master video layers now sit behind all scorebug artwork while keeping MASTER A and MASTER B order and cover scaling, so everything on screen stays visible.
- **Telestrator clear fades everywhere.** Clear and hold-timer clears now fade on every audience OutputWindow through one shared AnnotationBoard clear timer, then clear the shared ink and zones once instead of fading only the operator window and hard-cutting the outputs.
- **Macro thumbnails and tile sizes.** Macros that run a clip now show its thumbnail for clip/media steps, including single-cell cards. The tile size picker applies immediately and media macros respect 1×1, 2×1, 1×2 and 2×2 sizes instead of forcing two rows.
- **Console clock resets and room for custom values.** The game clock and play clock Set buttons are now reset icon buttons that return to the sport's starting time (for example 15:00 and 40). The Timeout Clock card is removed from the console, and Custom Values uses the freed room with smaller boxes, four per row and three rows per page (12 values per page).
- **Installer and Stream Studio disclaimer.** The setup folder box no longer takes focus on launch, visible setup text uses title case, and the green dot is replaced by the embedded ScorePlus logo. Stream Studio Disclaimer is capitalized in the notice window title/name, Live Book window title and banner.
- **Separate Camera Switch fill tags.** Camera Switch now has independent Fill A and Fill B output tag pickers, saved in preferences and used when taking each fill (Default falls back to the camera's own or route tag).
- **Detailed advertisement log and .spal export.** Every advertisement/video play now records its own run with start time, played duration, clip length and FULL or CUT SHORT status. The Advertisement Log window lists every run under each clip and exports the whole log as a ScorePlus Advertisement Log (`.spal`) file.

### Stage 5 House, live replay sync, animation fixes and studio controls

- **Work Together live replay reload.** Already-open Replay Booth and Replay Switch windows now load new replay desk, sequence and switch files the moment Work Together applies them (or the files change on disk), without closing and reopening. A rolling replay still waits for CLEAR or RETURN TO LIVE before the new desk is swapped in.
- **Work Together window state.** A new `windows` section syncs Multiview wall layout, Talkback pages, Live Switch choices, Live Clips fills and the Stage 5 House state. Open windows update live; preferences, keybinds, theme, device bindings and credentials remain machine-local. Playback/review/replay/media/design/display/layout values continue to sync in their existing sections.
- **Stage 5 House.** Per-camera capture settings (resolution, frame rate, exposure lock, audio on record, buffer length, reconnect, clock offset), camera health with degraded reasons on the media rail, reconnect with stale-frame rejection, segment/clip digests and clean full-disk stop. Pre-Show runs one pass/fail list for cameras, clocks, buffer depth, disk headroom, pack storage, permissions and licences. Retention previews rules against the library, protects pinned and cutup-referenced media, warns before quota and archives with verify. Storage map prices each game and frees the ring buffer while keeping published cutups. Multi-venue registry stores cameras, desks and permissions. Review failover journals marks as they are made and adopts in-progress marks after failover. Review marking/logging/drawing/publishing/deleting joins the audit trail; published cutups keep recipes and can be re-exported from the Review Library archive without the source game; deleting referenced media is refused with the reference named; pack exports stage beside the destination and reserve free space.
- **State and layer animations.** State changes and layer on/off takes now play their animation clips instead of snapping, including state-pair and layer clips built in the Animation Maker; Live Switch staged previews animate state and layer changes too.
- **Spin flip jump height.** Score animation rows and the default score motion now expose Jump (0–300 px), stored on the rule and applied to the Spin flip lift without changing its timing or spin.
- **Rounded rectangle corners.** Per-corner rectangle rounding now repaints immediately when the rectangle type, corner checkboxes or radius change.
- **Alt text distortion.** Holding Alt while resizing text in Display Studio stretches the lettering non-uniformly and saves Text stretch X/Y; previews and audience output match.
- **Display Studio size preview.** The downscale preview now has preset dimensions (Auto, 4K UHD, QHD, 1080p, 720p, 480p, Custom) and editable width/height fields, with target size and scale shown.
- **Telestrator output and lag.** Opening the Telestrator reuses and restores any existing audience window for that display without closing it. Output windows now run the saved-clip drawing timer only when a clip drawing is active, remove idle fullscreen pen shadow effects, cache layout/background values and skip duplicate clock-tick refreshes. Studio and canvas updates now take a clock-only fast path, skip unchanged styles/brushes/logos and skip blending when no layer uses a blend mode.
- **MASTER A / MASTER B video tags.** Videos tagged MASTER A or MASTER B fill the whole display with no tagged box; channel matching is kept separate from normal video boxes. Video, display and full-display surfaces use high-quality scaling for clean downscaling.

### Touchline (Stage 4), Work Together files and studio fixes

- **Touchline tablet review client (Stage 4).** The remote now has `/touchline` with Live control, Review and Coach modes under the same login. Review carries library search/filters, cutup playback, frame stepping, angle switching, drawing tools, frame notes, playbooks, practice scripts, player pages and expiring read-only share links (`/share/<token>`). Coach is a simplified large-target surface with only play, pause, step, angle, draw, note, next play and mark for review. The page is an installable PWA with a web manifest and service worker, and the remote no longer shows the experimental warning banner or its unused controls; the header links to Review and Coach.
- **Offline packs and sync back.** Download a game, cutup or filtered set as one verified pack at Original/1080p/720p/480p quality. The pack gives an estimated size and download time before starting, streams in the background with resumable HTTP `Range`, verifies every file's SHA-256 against the manifest before opening, refuses a bad pack naming the bad file, blocks expired packs, and supports pin/unpin, refresh (re-tagged clips show their new tags), remove with warning and clear expired. Offline playback keeps frame stepping, angles, drawings and notes; notes, drawings, read marks and review requests made offline queue in IndexedDB and sync back to the right play/frame through `/api/touchline/sync`. A damaged Touchline store recovers its last good backup.
- **Teaching tools and permissions.** Threaded notes with `@name` mentions, read state and a **Notes on me** filter keep the later edit when two clients edit the same note and save the older body as a revision. Shared sessions carry playhead, frame, play state and pointer. Playbooks hold diagram marks, position assignments and linked plays and import/export as `.spbook`. Practice scripts order segments with next/previous and a countdown timer. Player pages gather plays, notes, drawings and tendencies; share links expire, can be revoked, and a read-only or expired link cannot upload or edit (checked on the server for every route).
- **Work Together syncs everything.** Shared sections now include `review` (review library and cutup outputs), `replay` (Replay Booth layout/sequences and Replay Switch pages), `playback` (media/replay cue on air) and `files` (file manifest). Importing/opening a `.spg`, saving a game, putting layouts/states/layers or media/replay on air, logging/editing plays and saving replay desk files notify instantly. Newly added media and saved replay files transfer automatically over the authenticated, HMAC-signed, hashed file stream; virtual camera/screen/mic/speaker entries are skipped and paths map to each machine's local media folder. Drawing sidecars reload open clips after transfer, and a cue whose file is still arriving starts after download.
- **Score animations.** Every score preset now ends its last key exactly on its phase length and matches the existing value transition of the same name: Fade is opacity only, Wheel up/down rolls without an extra fade, Pop uses the built-in overshoot, Shrink wheel shrinks/holds/grows back, Shrink wheel/Flip/Spin flip match the Animation Maker keys, and Spin uses the 2.4 s Animation Maker length. Linear keys now play linearly in `MotionPlayback`. A score animation seconds rule stretches or squeezes the whole motion to exactly the chosen time.
- **Display Studio states.** The STATES section starts collapsed and opens only from the States button. The Update and Take buttons are gone; local edits auto-save into the selected state, switching states flushes pending edits first, and external state takes or other-window edits can no longer overwrite a selected saved look. This fixes one state's edit appearing in other states. A selected state-pair transition or saved animation (including Animation-kind clips) now owns the arriving take and its duration; the state's own **Arrives on** transition, seconds and clip run only when the pair selects none.
- **Studio canvas and shapes.** Rectangles can round all corners or any chosen corners through four corner checkboxes and the radius field, with old one-radius shows loading as all corners rounded. The grid/snap overlay draws white vertical and horizontal center lines (guides only, never artwork). A new **Other size preview** checkbox shows a view-only downscale preview at the next standard smaller raster (4K → 1080p, 1080p → 720p) without changing the layout. Selecting or clicking an item never snaps it to the grid; only dragging, resizing or nudging with grid snap on snaps it.
- **Multiview large tile.** The Large tile (`Large · 1/4 screen`) now takes one quarter of the wall (half width × half height) instead of half or the whole wall, and a large tile can no longer be half hidden under other tiles. Auto mode with a large tile uses a 4×4 base grid, a 2×2 wall keeps a large tile at one cell, rows grow to fit every tile, and the overlapping placement fallback is gone.

### Instant Work Together, pen shadows and clock shows

- **Score animation seconds.** A score animation's configured time now stretches or squeezes every keyframe and sets the animation duration to that time. A 1.2-second +6 rule on a 0.4-second Pop clip keeps playing through the full 1.2 seconds instead of ending at the clip's authored length.
- **Score motions respect their assigned side.** An animation aimed at a Home or Away score layer no longer moves the home side when it is assigned to away (or the reverse). An explicit Affects target is kept, the other side's score layer stays still even in a shared group, and a press on the other side plays no motion. A score motion with **Whole frame (automatic)** still moves the side that scored. The **Spin flip** score preset now matches the built-in Jump + flip transition (lift, full vertical flip, land) across its whole length.
- **Live Switch previews and take timing.** Live Switch's program monitor, preview monitor and multiview thumbnails now draw active Layout Conditionals (for example a play clock that turns red at 5) and refresh when a rule starts or stops matching; thumbnails cache by the rule-adjusted layout. A layer take publishes every member of a group as one serial through the selected part motion, and Live Switch's own refresh runs after the audience views start the hand-over, so a layer off/on no longer snaps late or lags. Preview sharing now says whether the main or Live Switch section changed, so Live-only staging and takes no longer refresh the audience output or other windows, and `ProgramSelection` raises changes only for selection, names or published indexes instead of every layer edit and take.
- **Division-only record and preview rail.** A record item with only the division record set prints `3-3` with **None** and `(3-3)` with **Parentheses**; `{{HOME_DIVISION_RECORD}}` and `{{AWAY_DIVISION_RECORD}}` follow the same choice. The main window's Program Preview rail has no scroll bar and does not scroll: the preview row takes the remaining height so all Quick Media / Quick Layouts buttons show in full above the pinned sound meter and audience monitor, and the OUTPUT/AUDIENCE caption above the audience monitor is gone. The division-record tokens `{{HOME_DIVISION_RECORD}}` / `{{AWAY_DIVISION_RECORD}}` now show the same division-record parentheses option on their own item.
- **Conditional macro layout steps.** Macro layout-state, layer and group steps can carry a layout guard and run only while that layout is on air. A new **Data layers** macro step turns off every layer showing a chosen data field (for example all play clock layers) on one layout or all layouts, with an optional on-air layout guard.
- **Video animations and attachments.** The Animation Manager can make **video animations** like video transitions — name, mark in, cut beat and chroma keys — with an **Attach to** choice of **Whole frame**, **Specific object** (layout and object) or **Tag**. The Transition Manager offers the same editor, lists video animations with their attachment label, and copies the attachment into A → B pairs. Attached clips play inside the target object or tagged video bounds on the canvas; an object/tag with no target falls back to the whole frame. Video animations save with the show and travel in node packages.
- **Program preview and launch chrome.** The output dropdown is gone from the Program Preview rail; the preview's display picker chooses what is shown. Preview and Quick Media / Quick Layouts sit in a scrolling section so Quick Layouts no longer clip into the rail. Quick Media and Quick Layouts now resolve their palette from the selected theme instead of staying navy, in the main window and detached panels. The launcher's **Load** and **Delete all** buttons use a custom template with a subdued hover instead of the pale-blue highlight.
- **Division record per record item.** Display Studio's record option is now a **Division record on this item** dropdown with **None** (default) and **Parentheses — 8-2 (2-1)**. Choosing Parentheses on one record item now sticks, prints the division record in parentheses when set in team details, and survives moving or reloading the item.
- **Animation Manager.** The Animation Maker has an **Animation Manager** button, like the Transition Manager: save score animations per layout and signed score change, manage the default score motion, open value templates (Shrink wheel, Spin, Flip, Spin flip and more) in the Animation Maker, and edit or delete saved animations. Saved animations now appear in Display Studio's **Behaviour · Value change** picker as well as the score animation and Animation pickers.
- **Score animations.** Layout Settings now offers **Spin** and **Spin flip** beside **Shrink wheel** and **Flip**, and the Animation Maker style list includes Shrink wheel, Flip and Spin flip. The score animation rows refresh when the animation library changes.
- **Review Library lists.** The PLAYS list shows each play's readable summary instead of `Scoreboard.Core.PlayRecord`; saved views and cutups show their names, never CLR type names.
- **Last Down.** The console button, phone remote and keybind label use **Last Down** / **Recall Last Down**. Recall restores the previous down, distance, ball spot, possession and field side like the Daktronics Recall Last Down key, arms from live hardware updates, and holds off repeated controller frames carrying the replaced down until the controller sends a new one.
- **Stream Studio disclaimer.** Opening Stream Studio shows a warning disclaimer, and the window keeps a disclaimer banner: Stream Studio is very broken and should only be used for testing.
- **Review Library access and appearance.** The Review Library tabs use the themed chip style and themed list brushes, so labels no longer sit white on white. The REPORTS tab shows a themed placeholder until a report is built and uses dark CSS in the preview for the dark theme; saved/opened HTML stays print-friendly white. The old **Review** header button and the temporary main-window Review strip are gone; the **REVIEW LIBRARY** card in the Control Room and the **Log Play**, **Plays**, **Cutups** and **Reports** buttons in Replay Switch open the library and its tabs. Replay Switch no longer has telestration or a Draw toggle. The operator draw window is renamed **Telestrator Window**.

- **Replay review flow.** **Log Play** and the Review Library buttons **Plays**, **Cutups** and **Reports** sit in Replay Switch; Replay Booth stays the referee review hub and no longer carries a Log Play button. Replay Booth labels read **Frame**, **Field**, **Mark** and **Live Edge**; **New Series** is capitalized across the console, keybinds, settings and remote. The Replay Booth CLIPS picker shows the clip label instead of `MediaEntry { Path = … }`, the P1/P2 presenter boxes fit their text, and the wall scrubber is always fully visible. All UI and documentation text uses **Color** (American spelling). Drawing-tool shadows are full opacity on live ink, review desks, clip overlays and export.

- **Instant Work Together.** A local edit is scanned and sent as soon as it is made: `CollabLink.NotifyLocalChange()` coalesces changes over 25 ms and exchanges immediately, with a fallback scan at ~200 ms and exchange at ~500 ms. Score, clock start/stop, design, venue, media, camera routes, preview choices and the Show page (macros and cues) all hook the local-change notification. An edit made while a peer exchange is in flight is sent again as soon as that exchange ends, so it is not lost.
- **Configurable pen shadow for every pen.** The Telestrator Window toolbar has **Shadow: On/Off**, **Shadow Color** and **Shadow size** (0–10; 0 turns it off). The shadow is shared by every pen surface — live ink and zones, the review desks, saved clip overlays and burn-in export — and is saved in `preferences.json` (`AnnotationShadowEnabled`, `AnnotationShadowColor`, `AnnotationShadowSize`, default on / black / 2.5).
- **Show window button sizing.** The **+ New macro** button now matches the other Show header buttons with the accent style (`MacroHeaderButton`/`MacroHeaderAccent`, uniform font, padding and minimum height, plus `MinWidth 116`).
- **Clock Shows in macros and conditionals.** Macro conditionals and automation rules can read **Clock Shows** (`Clock`, `Final`, `End of Reg.`, `Halftime`) as a condition and use **Clock Shows** as an action to change what the audience clock prints while keeping the time underneath. Macro steps can also set the clock message directly.

### Stage 3 — Review library: tagged plays, cutups, publishing and analyst reports

- **Shared play log.** Press **Log Play** in Replay Switch, press **● Log current play (F9)** in the Review Library (or press F9 in the console), open the library from the Control Room's **REVIEW LIBRARY** card, or press **Log Play** in the remote page's **PLAY LOG** card. A play captures teams, score, period, game clock, clock word, down, distance, possession, selected player, custom stats and the marked replay range; corrections replace the play by id so its clip, drawings and place in every cutup stay.
- **Search, filters and saved views.** The Review Library's PLAYS tab filters by team, opponent, player, play type, result, down, distance range, field zone, hash, period, score situation, rating, tag, date range, clip/drawing presence and free text (tags, teammates, notes, drawings). Clauses combine with AND by default or OR with **Match any**; a filter that matches nothing says so and keeps the previous result visible. Saved views remember the filter recipe.
- **Cutups.** Build manual cutups or attach a filter as a recipe, add plays, filtered plays, title cards and section breaks, trim play entries, set the transition, and rebuild recipe cutups to keep matching plays and append new matches. The summary shows item/play count, estimated length, angles needed and missing plays.
- **Publishing.** Publish a cutup as a **Video**, **Annotated Video** or **Review Pack** (zip with manifest, cutup, HTML report, drawing sidecars and README). Publishing checks every play's clip first and refuses with the play named if a clip is missing or trimmed away. Every publish records who, when, cutup, plays, filters and output path.
- **Analyst reports.** Build a printable HTML **Analyst report** from the current filter (down and distance, success by down, yards by play type, penalties by team and period, third down and red zone, player involvement, play list) and a **Pre-game sheet** against a named opponent; save the HTML or open it in the browser.
- **Persistence and migration.** Each game's library is stored atomically under `%LOCALAPPDATA%\ScorePlus\review\<game>.json` with a `.bak` fallback. b1.3 marked replays migrate once at startup into play records that keep their tags, rating, clock, period, score and clip path.
- **Remote play log.** `/api/plays`, `/api/plays/log`, `/api/plays/update` and `/api/plays/delete` back the remote page's **PLAY LOG** card (log, edit, update, delete); reads use a thread-safe snapshot of the shared library.
- **Core tests.** Filter algebra (AND/OR), report totals against a hand-counted game, cutup rebuilds, publish records, legacy replay migration, store backup recovery, and Clock Shows field/action tests.

### Work Together: multi-machine collaboration

- **Work Together** is a new Operations page for several control computers on one show. Each machine listens on a TCP port (8792 by default), exchanges the whole production with the peers in its list, and receives every change about one second after it happens. It uses explicit peer URLs, so Tailscale, another VPN or a routed LAN works; it does not need broadcast discovery.
- Everything is shared automatically: game and clock, layouts and displays, Live Switch takes, the Show page, venue, media library and camera routes, and the live camera switch. There are no per-part share switches; any desk can run any part of the show.
- A running clock has one owner, so a machine following the clock does not send its own tick back as a new version. Any real score, clock start/stop or other game edit still takes over.
- Exchanges are sealed and signed with a shared token. Logical versions with a stable machine-id tie-break make every machine settle on the same show after a drop or a late join. **SYNC NOW** sends immediately.
- The link runs in the console, not only while the Operations window is open.

### Stage 2 — Evidence: frame-anchored telestration

- **Frame-anchored drawing.** Strokes are vector marks stored in normalized picture coordinates with the frame captured at pointer-down. Scrub away and back and the drawing returns; window resizes keep it on the picture; saves beside the clip carry a schema version and a crash-recovery backup.
- **Annotation sets and presenters.** Name, duplicate, reorder, load and delete sets, per angle or shared across angles; the desk remembers the last set per camera. Each mark carries its presenter name and color so two presenters can draw with their own color.
- **More tools and presets.** Rectangle, ellipse, spotlight with dim outside, region magnifier, text label with leader line, angle arc, double-headed arrow, sequence numbers, hash marks, and a per-camera line of scrimmage / line to gain preset. Color and width presets include a high-contrast pair for bright boards. One row of labelled 32 px buttons is reachable by number keys; undo/redo, repeat last stroke and eraser are included, and clear-all asks first.
- **Drawing on the record.** Telestration works on the Replay Booth, on playing/paused clips, replays and stills in Live Clips, and on Replay Switch fills. Saved drawings also render over the matching clip on the output window during playback.
- **Burn-in export.** Export an annotated clip or still with the vector drawing burned in through ffmpeg; the annotation document is saved beside the result so it stays editable. A missing ffmpeg explains what to do instead of failing silently.
- **Remote hand-off.** The remote page shows the annotated frame, presenter legend and an annotated clip player; `/api/annotations/current`, `/api/annotations/clip`, `/api/annotations/frame` and `/api/annotations/video` support it.
- **Broadcast pen shadow.** The Telestrator Window's pen, highlighter and shapes have a full-opacity black shadow behind the color so they read like a broadcast pen.
- **Live drawings migrate.** b1.3 live-only strokes and zones load as one shared frame-0 set, and the existing live output path keeps its shared board behavior.

### Work Together previews

- **Every preview follows the group.** A new `preview` shared section carries the main preview/output display choices and staged layouts plus Live Switch's preview display, index and staged states/layers. Detached panels, audience monitors, Live Switch, Graphics Output, Camera Switch, Control Room, Live Book, Live Channel, Replay Booth, Live Clips, Replay Switch and Output windows refresh when remote edits or the shared preview change.

### Follow-up pass: take video, score timing, target timers and 4K

- **Pair and storyboard videos are take-only.** A video saved for an A → B pair, or chosen on a storyboard scene, now lives on `PublishedMotion` instead of overwriting the layout's own `TransitionVideoPath`. The next plain take uses the layout's design again.
- **Score animation timing per value.** Each score row has a time box: `Auto` keeps the clip's length, a number overrides it, and the canvas plays the row's time. The value is saved with the layout and travels in `.spg`, `.spl` and the node package.
- **Timecode dropdown** reads `HH:MM:SS`, `HH:MM` and `HH:MM:SS:MS` again.
- **Layout Settings** lost its ellipsis; **Clear Link**, **To Front** and **To Back** are capitalized.
- **Real-world target timers.** A custom clock can count down to `4:30 pm`, `4:22:05 pm` or `16:30`. It follows the wall clock, stops at 0:00, and Reset/Start re-arm the next occurrence. Typing an exact time turns it back into an ordinary clock.
- **Hardware owns the live values.** A controller frame carrying clock, score or period clears a software Final/Halftime message back to Clock, and the software clock stays paused while hardware is in control.
- **Final is always capitalized.** The graphic prints `Final`/`Final/OT`, or `FINAL`/`FINAL/OT` when the element's all-caps setting is on. Reports keep `FINAL`.
- **4K streams and windows.** Stream Studio, Live Channel, the provider push and the audience window follow the display's raster up to 3840 × 2160. A 4K push uses a 24 Mbps x264 target; a 1080p push keeps 6 Mbps. The audience window still fits the monitor's work area.
- **File coverage.** `.spg` carries the game, design and venue, including score timing, pair videos and target timers; `.spl` carries one layout; `.spd` now also carries the display's id, kind, automation rules and broadcast raster; autosaves keep the design. Tests cover all of them.

### Studio, clocks and transitions pass

- **Appear, hold, disappear** now holds for the chosen Hold time. The empty beat of HoldCut and HoldSwap uses `TransitionHoldSeconds` in full, whatever the crossing time is, and a repaint during the beat no longer puts the value back early.
- **Custom value timers** can be created with **Keep counting past 0:00 (overrun)**. An overrun timer keeps running below zero and prints `-MM:SS`; a timer without the option still stops at 0:00.
- **Clock Shows** gained **Halftime**. It prints `Halftime`, or `HALFTIME` when the element's all-caps setting is on. Macro clock steps accept Halftime too.
- **No Flag**, **Flag Down** and every flag name are capitalized. Old sentence-case flags are lifted to title case on load, on the control panel, in the flag hint and in automation choices.
- The Telestrator Window lost the **Arrow** tool. **Arrow end** stays and sits next to **Color**.
- **Timecode** in Display Studio is now `HH:MM:SS:MS`, `HH:MM:SS` or `HH:MM` (element timecode format), and the view ticks every 40 ms only for timecode elements, so the studio no longer lags.
- **Layout states** save their own hand-over again: updating a state's artwork no longer resets its Transition, Seconds or clip back to the layout's values.
- **Layout Conditionals** and **Layout Settings** moved from the DISPLAY card to the LAYOUT card beside the layout strip.
- Element logic gained **Shake (while matched)**: the value shakes while its condition matches and stops, with its own position restored, when the condition clears.
- New **Transition Manager** opened from the Transition Builder's **Transition Manager…** button. It edits, creates and lists layout transitions **A → B**, state transitions **A → B** and every saved video transition with its mark in, cut beat and chroma keys. Layout A → B pairs are saved with the show and take effect when B goes on air over A.
- Ready-made score motions carry stable ids, so the rule picker selects the saved clip after a reload.
- The **Mark In** scrubber in the video transition editor and in Live Clips is a designed rail with an accent fill and round handle.

### Drawing panel

- The arrowhead is now its own **Arrow end** toggle, independent of the brush. While it is on, a pen,
  highlighter or line stroke ends with the same head the Arrow tool draws, sized to the brush. The
  Arrow tool is no longer offered in the Telestrator Window, and a closed shape gets no head.
- Three new tools: **Zone** (a cone from the press point to the drag point, full color at both ends
  and a tint between them), **Spot** (a full-color ring around a tinted middle) and **Diamond**.
- The tool row wraps, so the tools fold onto a second line on a small window instead of running off
  the edge.

### Replay Switch pages and talkback pages

- The Replay Switch has pages: a page strip under the header, up to 8 pages, `+` and `−`. A page
  holds both fills (camera, label, rewind start, tag, hand-over, speed) and which fill the wall
  loads into. A page change never takes anything to air; while a replay this desk took is on air it
  is refused with a reason, so a rolling replay is never stopped.
- Talkback has the same pages, each with its own three lines (microphone, target speaker, level). A
  page change is refused while a line is held, so a live channel is never closed by it.
- The replay pages are saved in `replay-switch.json`; the talkback pages are saved in `talkback.json`
  and an older file still opens on page 1.

### Players, macros and score motions

- A player detail **Class** (FR, SO, JR, SR or anything else) sits under Position. It is saved in
  `rosters.json`, carried into the game snapshot, offered by `{{PLAYER:HOME:Class}}` and the studio's
  player-field picker, and kept by a roster import, the export and the game report.
- New macro step **Player — put a chosen player on air**: pick the side and the player, and the
  graphic prints that player at once. An empty or unknown player does nothing.
- A score motion can now name the layer it moves (**Affects**), so a +3 can move the score plate and
  leave the rest of the layout still. The default motion has its own target, and an empty target
  keeps the old automatic behaviour.
- A state pair can name its animation: the pair row offers the state's own hand-over, the built-in
  presets, the Transition Builder clips and the saved animations.
- **Video library…** in the transition strip manages the saved video hand-overs: create one, use it
  for a layout, edit it, or delete it from every list.

### Live Clips

- Pause now holds the clip on the fill, the preview and the audience. It used to reach the programme
  only when the window still remembered which fill was on air, so a clip taken by a macro or the
  media dock kept rolling. A pause never wipes or restarts the position, and a clip that ends reads
  RESUME instead of PAUSE.

### Layout settings, score motions and sounds

- The studio's Motions… button is now Layout Settings, and its window holds the transition, the score motions, the sounds and the state hand-overs in one place.
- A score change with no row of its own plays the layout's default score animation, so a +2 or a
  correction still animates on a layout that only designs +3 and +6.
- Sound effects: a sound for the layout going on air, a sound for a chosen or taken state, and a
  sound for a layer switching off. A missing file stays silent.
- State hand-overs are saved per state pair  (for example Main → State 2 or State 1 → State 4), and several pairs can share one clip. A pair
  is designed in the Transition Builder.
- Live Switch previews a layer change like a state change: the chip stages it and TAKE publishes it
  through the part motion, so a stray click no longer takes a layer off the programme.
- Sound files travel with the show in the node package.

### Stream

- The channel player asks for the next picture on one kept-alive connection, and the headend answers
  only with a picture that is newer than the last one. A viewer never draws the same picture again.
- A channel stream surface now follows every game value, not only the clocks. It used to keep the
  picture it was built with, which read as a still image after a score or a state change.
- Stream Studio never sends a picture below 720p, and JPEG quality is 92. It used to shrink the
  wire picture to 960px when a frame was slow, which looked blocky on a television.
- Stream Studio and Live Channel render at 30 and 20 pictures a second instead of 60. A full-HD
  rasterise of every frame on the dispatcher was what made the audience view and the program
  preview stutter while a stream was live.

### Replay Switch (new desk)

- Added a replay-only switch window: a wall of every replay camera, two fills, a target fill, and a
  take panel.
- A fill holds a camera, its own rewind start, its own hand-over and its own tag.
- Each fill decodes its own picture, so two fills can hold two different moments of two cameras.
- Each fill has one start bar (where the replay begins) and one speed bar (how fast it plays).
  The separate position bar is gone: the start bar is the only place control.
- TAKE sends a fill to air on its own transition; CUT sends it with a hard cut.
- A take no longer starts the replay by itself. It goes to air on the frame it holds, and ▶ rolls it
  from the start point at the speed the bar shows.
- Picking a camera loads a held frame instead of starting the replay on its own.
- REFRESH reads the cameras again and puts both fills back on their rewind point.
- Added CLEAR, which takes the replay off the audience output and leaves the published layout on
  screen. Live Clips gained the same button.
- Added a preference for timed updates: off by default, with 1 to 60 seconds between reads.

### Cameras and animations

- A camera is captured and recorded at the rate the device delivers, not a fixed 15 fps. Each clip
  carries the rate it was written at, so a replay plays at real speed and slow motion has every
  frame the camera gave.
- A hold crossing keeps its own empty beat. A repaint during the beat wrote the design opacity back,
  so a three-second wait ended after one clock tick.
- The debug console lines left in the value crossing and the clear phase are gone.

### Replay

- The replay desk keeps the shared playhead, frame steps, fields, shuttles and marks from the
  booth.
- A camera take now overrides a replay, on air or waiting, and returns the programme to the live
  camera with its own hand-over.
- A replay take arrives on the frame it holds. The Replay Switch's ▶ starts and stops it.
- The Replay Switch keeps its own decoder, so the booth's playhead is not moved by the other desk.

### Switching and cameras

- Camera Switch routes each camera to any displays, venue channels and tags.
- Camera takes follow a house programme routing by default.
- Camera source slots can be paged and reordered.
- Live Clips puts a take in the audience monitor, rolls the clip in the fill, rewinds to the mark in
  on TAKE, and says when the programme refused a take.
- Live Clips gained RESUME and STOP, and macro buttons show a media poster.
- Per-take output tags: a take can go to a chosen video box, Default or GLOBAL.
- The multiview opens from Control Room, and every b1.3 window shares the same show file.
- Venue channels mirror their display's published layout.

### Display Studio

- Layout states capture layer visibility, positions and the hand-over, and can be taken as a look.
- Layer groups appear as layers in Live Switch, and macros can toggle layers, groups and states.
- Live Switch lists every layer and group of a layout, not only the first few.
- Each layout keeps its own layer on/off state and comes back as it was left.
- The layer and group chips follow the selected theme.
- Score animations play per exact signed score change, so +3 and +6 can move differently, and the
  motion list holds value-change moves such as Wheel up, Fade, Slide, Zoom and Shrink wheel.
- The score animation rows follow the theme.
- Score video rules were removed from the studio; a clip is now fired from a layout conditional's
  Play Media action instead.
- Added logo and media rotation, square-ended timeout bars, optional rectangle corners, a line
  shape, and gradients and textures painted on a shape's own silhouette.
- Long team names stay on one line and shrink to fit their plate.
- TGA and EXR textures import beside PNG, JPEG and TIFF.
- A plain serial board can carry any field, such as a two-digit play clock.

### Motion and transitions

- Reworked the motion timeline: one keys panel for motion, color and return keys, rows that keep
  their own start, drag to start later, trim grips, step easing, frames and zoom, a graph editor and
  stage keying.
- Layout states and part switches animate through their own clips.
- A whole-graphic key is a default rather than an override, and the timeline scrub follows the
  pointer across every phase.
- Added a video transition maker: a clip, a mark in, a cut beat and chroma keys.
- A video transition now carries a name and a tag as separate fields, and its window follows the
  theme.
- The transition builder has a New video transition button that opens that maker, and a saved entry
  appears in every transition list.
- Video boxes left the transition builder and animation maker; a video box is a Display Studio
  element.

### Conditionals

- Added a Play Media action: it picks a clip, a mark in, an output tag, a chroma color and a
  tolerance.
- Conditions cover score, game clock, play clock, shot clock, timeout clock, period, added time and
  sport values, with equal, not equal, greater, less, greater-or-equal and less-or-equal.
- The chroma is applied to the matching video boxes while the clip plays and put back afterwards.

### Stream and venue

- Stream Studio renders at 60 frames a second while it is live or pushing, and at 30 when idle.
- The frame encode runs on a worker thread, so the next frame is not held behind the last one.
- The provider push runs at 60 frames a second with a 6 Mbit cap.
- The browser player waits for a fresh picture instead of resending the same one.
- The browser player now holds one open picture stream, so the browser decodes pictures as they
  arrive instead of asking for each one and waiting for it to load.
- The in-app stream encoder makes 60 pictures a second, not 30.
- The frame size steps down in 160 pixel steps when the machine cannot render and encode in time,
  and steps back up when it can, so the rate stays at 60. The picture keeps its shape.
- The delivered picture keeps its own shape, with the width capped at 1920 and no upscaling.
- Closing Stream Studio while a push runs hides the window and keeps the stream up; reopening it
  returns to the same stream.
- Stream Studio can locate ffmpeg.
- Streams advertise combined, picture-only and sound-only links behind a chrome-free player.
- The stream picture renders at the display's own raster, so it fills the frame.
- Added venue fleet and streaming surfaces, camera compositing and channel health.
- Added shared venue channels and saved layout colors to Live Channel and Live Switch.
- The venue timecode can chase a real-world clock in a chosen time zone.
- The operations desk adds the audit trail, lease failover, versioned backups, LAN monitoring,
  signed node rollouts with rollback, and a rehearsal mode.

### Show, files and nodes

- Added the show spine with the ordered cue list and transport, the practice timer, workspaces and
  the phone cue strip.
- Per-element logic, canvas zones, layer blending and team identity switching.
- Added the DATA feed editor, with player mapping and CSV/JSON export.
- Local and headless node agents with sync groups, versioned packages, health, rollback and stale
  state handling.
- Content edits push themselves to connected nodes through a debounced, fingerprint-checked
  package, and a node answers Verify with the signature of what it holds.
- A `.spg` carries the venue document with the game and design; a `.spv` round-trips every venue
  field.
- Wayfinding boards and emergency presets can own a display while an emergency still reaches every
  screen.
- The venue surface names the takeover or emergency holding the room.

### Keybinds and settings

- Every window owns its own shortcut list, with a themed keybind picker and a Remove button.
- Added Replay Switch and Camera Switch shortcut scopes: target fills, takes, cuts, camera
  stepping, play/pause, rewind start, refresh, clear and return to live.
- The show page and output monitor choose which display they show and which one Update Output
  publishes.
- The Replay Switch timed-update choice lives in Preferences.

### Fixes

- A score animation saved for a value now plays on the score layer that changed. The layer's own
  transition no longer runs under it, which is why a saved motion looked like the default.
- A score motion scales to the layer's own size, so a wheel or slide is as visible on a small tile
  as on a full frame.
- A score motion keeps its own opacity and position while the clock repaints the layout.
- The empty beat lands the newest value without restarting, and ships as both a cut and a fade.
- The canvas keeps the outgoing layout, so moves, state takes and repeated takes animate instead of
  snapping.
- The operator window's lists follow the theme instead of the system white plate.
- Talkback gained three lines and peer devices; venue cues gained a stop.
- The test suite proves every game value saves and syncs live.

### Removed and changed

- Operator accounts, roles and sign-in are gone; any machine runs the show locally.
- The main SHOW tab was removed in favour of the Control Room Show card.
- Score video rules were removed and replaced by the conditional Play Media action.
- Video boxes were removed from the transition builder and animation maker.
- Picking a camera in Replay Switch no longer starts the replay by itself.
- A replay in the Replay Switch starts paused; the play button starts it and TAKE arrives rolling.

## b1.2 and earlier

See the tagged releases on GitHub for the changes before b1.3.
