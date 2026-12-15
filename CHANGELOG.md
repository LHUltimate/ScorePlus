# Changelog

Newest first. One section per version. Every entry comes from a commit on the branch or from the
working tree for the version below.

## b1.3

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
- The operator draw window lost the **Arrow** tool. **Arrow end** stays and sits next to **Color** (renamed from Colour).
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
  Arrow tool is no longer offered in the operator draw window, and a closed shape gets no head.
- Three new tools: **Zone** (a cone from the press point to the drag point, full colour at both ends
  and a tint between them), **Spot** (a full-colour ring around a tinted middle) and **Diamond**.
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

- Reworked the motion timeline: one keys panel for motion, colour and return keys, rows that keep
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

- Added a Play Media action: it picks a clip, a mark in, an output tag, a chroma colour and a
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
- Added shared venue channels and saved layout colours to Live Channel and Live Switch.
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
