# ScorePlus roadmap

Five stages, built in order. Each one ends with something an operator can run a game on, and each
one is described three ways: what it **adds**, what it **fixes**, and what it **improves**. The plan
is arranged around three ideas that decide whether a review product is trusted on a Friday night:

1. **Angles** — every camera, one playhead, and a picture that can be stopped on the exact frame
   that settles the question.
2. **Evidence** — drawing on that frame, saving the drawing with it, and putting it in front of the
   people who have to decide.
3. **Library** — the game turns into tagged plays, cutups and reports that coaches, analysts and
   officials can search, share and watch again without a production operator in the loop.

Everything else in the plan exists to make those three usable at a venue: capture, storage, time,
permissions, offline copies and the operations that keep them honest.

## How this plan works

1. **Stages stack.** Later work reuses earlier plumbing — the capture ring buffer, the shared
   playhead, the annotation layer, the media library, the publish pipeline, the event log. Doing
   them out of order means building the same thing twice.
2. **Replace, don't duplicate.** No stage adds a second version of something ScorePlus already has.
   New capability lands inside the existing window, tab, model or file, and the old path is retired
   in the same release, with migration. A second surface that does the same job is a bug.
3. **Software only.** Everything runs on ordinary computers already in a control room, plus the
   venue's own screens and the phones already in people's pockets. No proprietary media players,
   processors, switchers or appliances are required; third-party hardware is reached through its
   published SDK or standard protocol, never by copying its code.
4. **Every stage names its fixes.** A stage that only adds features grows the pile of bugs the next
   stage has to carry. Each stage below lists the defects it clears as part of the work.
5. **Stages are named, not versioned.** Each is cut into releases under the version current at the
   time (b1.3 today). The version only changes when a new number is given.

| Stage | Theme | Headline | Size |
| --- | --- | --- | --- |
| 1 | Angles | Frame-accurate, synced multi-angle review on one desk | L |
| 2 | Evidence | Telestration that belongs to the frame and travels with the clip | L |
| 3 | Cutups | Tagged plays, cutups, published clips and analyst reports | XL |
| 4 | Touchline | Coaches and analysts reviewing on a tablet, online or offline | L |
| 5 | House | Capture, storage and operations that hold up on a game night | XL |

## Where b1.3 already stands

The plan starts from what the build actually does, so nothing below re-sells existing work.

- **Display Studio** designs layouts with text, logo, shape, image, video, HTML and clock elements,
  gradients, procedural finishes, imported texture pictures, blend modes and effects.
- **Transition Builder and Animation Maker** edit a clip's phases, tracks, colour keys, pieces and
  triggers; clips travel with the layout and the show file, and are reused for state hand-overs,
  part motion and score reactions.
- **Live Switch** owns PROGRAM/PREVIEW, layers, groups, part motion, layout states, multiview,
  clips, cameras, audio routing, replay and the broadcast strip.
- **Replay booth** already records a rolling window from every camera, scrubs all angles on one
  shared playhead, plays and pauses, steps in seconds, runs at 0.1–2.0×, shows a camera wall with
  selectable angles and a stoppage clock, and marks an in/out range with a rating, tags and the
  game clock, period and score attached. A marked range saves into the media library.
- **Annotation** already draws freehand, line and arrow strokes over a live output with adjustable
  width and a fade hold, and shares one stroke collection between the operator's window and every
  audience window on that display.
- **Media** has a library, playlists, playback, replay speed, scrubbing, clear and a replay that can
  be sent to air; **macros** can start a replay at a chosen speed.
- **Remote** is an HTTP control page for a phone or tablet: score, media, roster, penalties, cues,
  keybinds and a camera wall with frames.
- **Reports** already produce the printable game report (score, every value, both rosters, event
  timeline) and a monitoring report for nodes and displays.
- **Storyboards, cues, automation, data feeds, rosters, team identity, brand kit, sponsors, tickers,
  league cloud, nodes and sync groups, broadcast profiles, fill+key output, device hub, venue
  scheduling, playlists, proof of play, roles, audit, failover, backups, rollouts, rehearsal and
  monitoring** all exist at some depth.

What is missing is the review product around that plumbing: the playhead is measured in seconds
rather than frames, angles are assumed to be in sync rather than measured, a drawing cannot be
attached to a frame, a play cannot be logged as an object, and nothing turns a game into a cutup,
a report or an offline pack.

---

# Stage 1 — Angles: frame-accurate, synced multi-angle review

**Why first.** Every later stage points at a frame: a drawing sits on one, a cutup is trimmed to
one, a report references one, a coach pauses on one. If the playhead is a float in seconds, all of
that is approximate forever.

### New features

**One review desk**

- The replay booth becomes the review desk instead of gaining a sibling: camera wall, playhead,
  angle switcher, marks, telestration and the clip list on one surface, in the same window that
  already owns the wall and the transport.
- A **frame readout** beside the scrub bar showing the frame number, the timecode and the time back
  from the live edge, all read from the same clock.
- **Frame transport**: step one frame forward or back, step a field, jump to the previous or next
  mark, and hold a frame while the cameras keep recording.
- **J/K/L shuttle** with speed ramps, comma and period for frame steps, and Space for play/pause,
  all bindable like every other replay key.
- A **timeline strip** under the picture with camera-activity bars, marks, the marked range and the
  live edge, so what exists in the buffer is visible before a scrub.

**Angles that are actually in sync**

- **Per-camera offset**: each angle can be nudged by frames to line up with the reference camera,
  with a "line up on this frame" action that solves the offset from a clap or a scoreboard clock.
- **Drift measurement**: each camera's arrival time is compared with the reference and the drift is
  shown in milliseconds; a camera that drifts past a threshold is flagged rather than silently
  skewing the review.
- **Angle roles**: name each camera and give it a role (wide, tight, end zone, bench, iso, goal),
  which the desk, the remote page and the exports all read instead of "Camera 2".
- **Angle switching during a replay**: cut between angles while the replay plays, with the cut
  recorded as part of the replay sequence so it can be repeated or exported.
- **Compare mode**: two angles at the same frame, side by side or blended with a slider, for the
  decisions that need two views at once.
- **Zoom and pan on a frozen frame**: scale up to 8× around the pointer with a smooth pan, a
  magnifier loupe, and per-sport region presets (goal line, sideline, net, plate) that jump the
  view to where the question usually is.

**Replay sequences**

- A replay sequence is a short, saved object: angle order, in/out per angle, speed per segment,
  holds and the transition between them. It plays to air from the desk, from a cue or from a macro.
- **On-air tally and cancel**: while a sequence plays, the desk says which angle is live and how
  long is left, and a cancel returns the program to the layout cleanly.
- **Replay sting**: a sequence can name one of the existing clip animations as its in and out, so a
  replay arrives like the rest of the show rather than with a hard cut.
- **Replay depth window**: the desk shows how many seconds of buffer exist per angle and warns
  before a marked range reaches past the oldest camera.

### Fixes

- Scrubbing no longer re-snapshots every camera; a seek stays a seek, and the wall does not stutter
  while the playhead moves.
- The marked range clamps to the shallowest angle that is actually in the buffer, instead of
  producing a clip with a black tail.
- A camera that drops out mid-replay holds its last frame and says so, rather than freezing the
  whole desk.
- The camera wall stops reordering itself when a camera reconnects; roles and order are saved.
- Pausing, switching angle and resuming no longer loses the playhead by a fraction of a second.
- A replay that is still being written cannot be played half-finished; the desk says "not ready"
  with the remaining seconds.

### Enhancements

- The buffer strip and the wall share a highlight, so clicking a bar and clicking a tile select the
  same camera.
- Speed, angle and step size are remembered per operator and per sport.
- The desk opens on the angle that was last on air, not on camera 1.
- Every replay action is reachable from the keyboard, the camera wall, the remote page and a macro.

### More: performance, reliability, migration

- Frame-accurate seek within one frame at 1080p60 for six angles on integrated graphics; the
  measured seek latency is printed in the status line.
- Capture keeps running while the desk is busy: a heavy scrub may drop preview frames, never
  recorded ones.
- Angle roles, offsets and order are saved in the game file with a schema version, and b1.3 games
  open with sensible defaults.
- Core tests for offset solving, drift, clamp-to-buffer and sequence playback; a smoke run that
  steps frames, switches angles mid-replay and asserts the frame number at the output.

### Exit

An official stops on the exact frame, lines up two angles, cuts between them while the replay plays,
marks the range and sends it to air — all from one desk, with the frame number and the drift on
screen.

---

# Stage 2 — Evidence: telestration that belongs to a frame

**Why second.** A drawing is only evidence if it stays on the frame it was made on and arrives with
the clip. The app already draws on a live output; this stage moves that ability onto the record and
makes it part of the file.

### New features

**Drawing on the record**

- Telestration works on a paused replay frame, on a playing clip and on a still, using the tools
  that already exist plus the ones below; the live-output path stays as it is.
- **Frame anchoring**: every stroke stores its frame, so scrubbing away and back brings the drawing
  back with the picture, and playing through shows each stroke where it was made.
- **Annotation sets**: name, duplicate, reorder and load a set; a set can be per angle or shared
  across angles, and it is saved beside the clip with a schema version.
- **Tools**: rectangle, ellipse, ellipse-fill spotlight with dim outside, region magnifier that
  enlarges a circle of the frame, text label with a leader line, angle arc, arrow with a head at
  each end, sequence numbers, hash marks, and a "line of scrimmage / line to gain" preset that snaps
  to the field markings the operator sets once per camera.
- **Colour and width presets** per operator, plus a high-contrast pair for a bright stadium board.
- **Undo and redo** for strokes, with named steps in the existing undo stack; eraser by stroke and
  clear-all guarded by a confirmation.
- **Telestration while live**: the same tools on the program output, still shared to every audience
  window on that display, with the fade hold that already exists.

**Putting it in front of people**

- **Annotated replay to air**: a sequence from Stage 1 can carry its drawing, so the board shows the
  frame and the evidence together, with the drawing on the correct frame of the replay.
- **Burn-in export**: render a marked range with its drawing and look into a file, and keep the
  drawing as data next to it so it can be edited later.
- **Presenter mode**: a second operator can draw while the first keeps the playhead, each with their
  own colour, and the desk names who drew what.
- **Hand-off to the remote**: the remote page shows the annotated frame and can play the annotated
  clip, so the person deciding on the far side sees what the desk sees.

### Fixes

- A stroke made while the playhead is moving no longer lands on whichever frame happens to be
  current when the mouse is released.
- Resizing the window no longer moves drawings off the picture; strokes are stored in picture
  coordinates, not window coordinates.
- Leaving the desk and coming back keeps the annotation set instead of clearing the frame.
- The fade hold no longer expires while a stroke is still being drawn (the ordering the live output
  already gets right).
- Clearing annotations cannot be triggered by the same key that clears the program.

### Enhancements

- Tool palette as a single row of labelled buttons at 32 px, reachable from the keyboard by number.
- A "repeat last stroke" action for marking the same spot play after play.
- The desk remembers the last set per camera, so a second look at the same end zone starts where the
  first one stopped.
- Drawing on a still from the media library uses the same tools and the same file format.

### More: performance, reliability, migration

- Strokes are stored as vectors with their frame, so a 4K export re-renders them crisply rather than
  scaling a bitmap.
- Annotation files gain a schema version; drawings made in b1.3's live path migrate into a set.
- A crash during annotation keeps the last saved set and offers it back.
- Tests: stroke-to-frame binding through a scrub, coordinate stability across window sizes,
  burn-in parity with the preview, and migration of the live-only format.

### Exit

An analyst stops on the frame, circles the ball, writes a two-word note, plays the clip with the
drawing arriving on the right frame, exports it with the drawing burned in, and the same annotated
frame is visible on the tablet on the far side.

---

# Stage 3 — Cutups: tagged plays, published clips and reports

**Why third.** Angles and evidence are per-play tools. A coaching staff needs the game as a
searchable set of plays, and a season as a library — which needs a play to exist as an object with
data attached, not as a trimmed file with a clock string in its name.

### New features

**Logging a play**

- One key logs the current play from live or from the desk. The log fills from the game state that
  already exists — teams, score, period, game clock, play clock, down, distance, field position,
  possession, the selected player and any custom stat — and the operator corrects only what the
  console cannot know.
- **Play fields**: play type (run, pass, kick, penalty, turnover, timeout, review), result, yards,
  player and teammates involved, formation or set, pressure, hash, direction, and free notes.
- **Marks attach to the play**: the in/out range from the desk, the angles that cover it, the
  telestration set and the rating all belong to the play record instead of to a loose file.
- **Corrections are edits, not new plays**: changing a play's data keeps its clip, its drawings and
  its place in every cutup that already uses it.
- **Logging from the remote**: the same form on a tablet, so a second person can log while the desk
  drives the playhead.

**The library**

- **Filters**: team, opponent, player, play type, result, down, distance, field zone, hash, quarter,
  score situation, rating, tag, date and free text; filters combine and can be saved with a name.
- **Saved views** per coach: "our third downs", "their red zone", "every penalty this half".
- **Cutups**: drag plays into a sequence, reorder, trim per clip, insert title cards and section
  breaks, add the clip transition the rest of the show uses, then save the cutup in the library with
  its filter recipe so it can be rebuilt when the game grows.
- **Publish**: export a cutup as video, as an annotated video, or as a review pack for Stage 4;
  every publish records who, when, which plays and which filters produced it.
- **Search everything**: thumbnails, play data, notes and drawings are all searchable from one box.

**What the data is for**

- **Analyst report**: counts and tendencies built from the play log — plays by down and distance,
  success rate, yards by play type, penalties by team and period, red-zone and third-down summaries,
  player involvement — printed from the same HTML pipeline as the game report, with the filters that
  produced each table written on it.
- **Pre-game sheet**: the same report run against the opponent's previous games, as a printable
  one-pager.
- **Board moments from logged plays**: a logged play can drive the scorebug through the existing clip
  and reaction system — a replay sting, a celebration on a scoring play, a lower third naming the
  player. The 3D camera, the unified timeline and the reaction designer described in earlier drafts
  belong here, built on the clip model that already exists, not as a parallel feature set.

### Fixes

- A play logged while the replay is still recording becomes playable the moment its range is
  complete, instead of failing silently.
- Deleting a play no longer deletes the clip it shares with another play or cutup.
- Renaming a team or a player updates every logged play and saved filter instead of leaving orphans.
- A filter that matches nothing says so and keeps the previous result visible, rather than showing a
  blank library that reads as data loss.
- Exporting a cutup with a missing clip refuses with the play named, instead of writing a short file.
- Two operators logging at once merge by play id instead of overwriting each other.

### Enhancements

- Keyboard logging: a play type per number key, Enter to save, and the next play pre-filled from the
  previous one.
- A cutup can be opened from a report table, filtered to exactly the plays the table counted.
- The library shows a season view: games, opponents, and the plays that repeat across them.
- Every cutup shows its length, play count and the angles it needs before it is published.

### More: performance, reliability, migration

- A season of 20 games with 3 000 logged plays, 400 cutups and 20 000 clips opens and filters in
  under a second on an ordinary laptop.
- The play log and cutups are saved with the game and survive a crash; writes are atomic and a
  failed import never replaces a good library.
- Schema versions for plays, filters, cutups and reports, with b1.3 marked replays migrating into
  plays that keep their tags and clock data.
- Tests: filter algebra, report totals against a hand-counted game, cutup rebuild from a recipe, and
  publish records.

### Exit

A video coordinator logs every play of a half without leaving the desk, filters to the opponent's
third downs, builds a six-play cutup, publishes it, and hands a coach a report and a clip list that
agree with each other.

---

# Stage 4 — Touchline: coaches and analysts on a tablet, online or offline

**Why fourth.** The people who learn from the game are rarely at the desk. They are on a sideline, in
a locker room, on a bus or on a plane, and the product is only as good as what reaches them there.

### New features

**A review client, not a remote**

- The existing HTTP page grows into a review client with two modes: live control (what it does
  today) and review (library, cutups, plays, drawings). One page, one login, one set of permissions.
- **Offline packs**: download a game, a cutup or a filtered set as one verified pack — video at a
  chosen quality, drawings as data, play data, notes and thumbnails — with resumable transfer and a
  digest check before it opens.
- **Offline playback** with the same frame stepping, angle switching and drawing visibility as the
  desk, then a sync back that uploads notes and drawings made while disconnected.
- **Coach view**: a simplified surface with large targets, no production controls, and only the
  actions a coach needs (play, pause, step, angle, draw, note, next play).

**Teaching on the clip**

- **Notes on a frame**: threaded comments anchored to a play and a frame, with mentions, read state
  and a filter for "notes on me".
- **Shared session**: several people watch the same cutup with a shared playhead and a pointer, so a
  position coach can talk a player through a rep without being in the same room.
- **Playbook**: play records with a diagram drawn from the existing telestration shapes, assignment
  notes per position, and linked clips; import and export as one file that travels with a team.
- **Practice script**: an ordered list of plays with next/previous, a linked clip per play, and the
  existing practice timer driving the segments.
- **Player pages**: a player's plays, notes, drawings and tendencies in one place, shareable as a
  read-only link that expires.

### Fixes

- The remote page stops being an experimental surface with a warning banner; every action it offers
  is either supported or removed.
- A phone that loses the network mid-review keeps its place and its notes instead of reloading.
- A pack that fails its digest refuses to open and says which file is bad.
- A clip that was re-tagged after a pack was made shows its new tags when the pack is refreshed.
- Two clients editing the same note no longer lose the later edit; the older one is kept as a
  revision.

### Enhancements

- The client installs to a home screen and opens like an app, without a store listing.
- Downloads run in the background and survive a phone call.
- A coach can mark a play for review from the sideline, and it appears on the desk as a request.
- Every pack says how big it is and how long the download will take before it starts.

### More: performance, reliability, migration

- A 60-play pack opens in under three seconds on a mid-range tablet and plays at the quality chosen,
  with the drawings already aligned to their frames.
- Offline storage is managed: old packs expire, the client warns before it removes one, and a pack
  can be pinned.
- Permissions are checked on the server for every pack and every note; a read-only link cannot
  upload.
- Tests: offline round trip including notes and drawings, digest failure, expired link, and two
  clients on one note.

### Exit

A position coach downloads the first half on a tablet at the locker room door, watches it on a bus
with no signal, draws on four plays, writes notes on two, and everything lands back on the desk the
next morning in the right place.

---

# Stage 5 — House: capture, storage and operations that hold up

**Why last.** Review multiplies everything before it: more cameras, more files, more people asking
for a copy. This stage makes the pile survive a game night, a power cut and a season.

### New features

**Capture**

- More angles with per-camera settings (resolution, frame rate, exposure lock), per-camera health,
  reconnect with backfill, and a plain statement on the desk of which camera is degraded and why.
- **Audio on the record**: the venue feed or a chosen microphone recorded with the ring buffer, so a
  review clip has sound when the question is about a whistle.
- **Buffer policy**: length per angle, memory ceiling, disk spill, and behaviour under pressure that
  drops the oldest angle's oldest frames rather than stopping every recording.
- **Clip integrity**: a clip is finalised with a digest, and a crash mid-write leaves a playable file
  up to the last complete segment plus a repair note.

**Time and storage**

- **One capture clock** for every angle with the drift measured in Stage 1; a saved offset per camera
  per game; a clock-change (period, overtime) recorded so a review can be found by game time.
- **Retention**: rules by tag, rating, play or age, with a quota warning before the disk fills, an
  archive tier on an external drive or a network share, and a verify pass that reads files back.
- **Storage map**: what each game costs, what can be freed, and a one-action "free the buffer, keep
  the published cutups".

**Operations**

- **Review failover**: a second review machine keeps recording and can take the desk; a rehearsed,
  timed failover with a written procedure, and the desk says which machine is recording.
- **Multi-venue**: cameras and desks per venue, joined by the same registry and permissions, with a
  remote desk reviewing a venue's angles over the LAN.
- **Audit for the review product**: who marked, logged, drew on, published or deleted what, and when,
  joining the audit trail that already exists for scoring.
- **Pre-show integrity check**: cameras present, clocks aligned, buffer depth, disk headroom, pack
  storage, permissions and licences, reported as one pass or fail list before the game.

### Fixes

- A camera that reconnects no longer replays stale frames into the buffer.
- A full disk stops new recordings with one clear message instead of silently truncating clips.
- A pack export can no longer fill the system drive by streaming into the temp folder.
- Deleting a game's media cannot break a published cutup that still references it; the reference is
  reported first.
- Failover no longer loses the last marked range; marks are written as they are made.

### Enhancements

- The desk shows a single "record" state for the whole venue: which machines, which cameras, how
  much buffer, how much disk.
- Retention rules are previewed against the current library before they are saved.
- Every published cutup can be re-exported from its recipe without the source game being present, if
  its clips are still archived.

### More: performance, reliability, standards

- Six angles at 1080p60 plus one desk review surface on a single mid-range workstation, with
  recorded frames never dropped while the desk is busy; measured and printed.
- No blocking IO on the UI thread; capture, export and pack building run off the dispatcher.
- Every file the product writes is versioned, atomically replaced and verified on read.
- Tests: disk-full behaviour, camera reconnect, failover with an in-progress mark, retention preview,
  audit entries for review actions, and a simulated game night from first camera to published cutup.

### Exit

Six cameras record through a two-hour game, the desk fails over to a second machine without losing a
mark, a season of cutups still opens after the source games are archived, and the pre-show check
would have caught every problem before kickoff.

---

# The quality bar every stage is held to

A stage is not finished when the happy path works. These apply to everything it adds.

- **Every state is designed**: empty, first-run, loading, partial data, stale camera, offline,
  locked, read-only, error, and "too much content to fit". No blank rectangles and no control that
  silently does nothing.
- **Every action is recoverable**: undo with named steps, a confirmation on anything destructive or
  on air, autosave with a visible time and a recovery point after a crash.
- **Every error is explained**: what failed, why, what it affected and the next action, in the
  operator's words, with a copyable diagnostic. One failure, one message.
- **Every field is validated**: ranges, units and formats checked on entry and on paste, with the bad
  value kept visible instead of silently reset.
- **Frame truth**: anything that names a time also names its frame, and every surface agrees on which
  frame is current.
- **Keyboard first**: a shortcut for every command, visible focus, Tab order that follows the screen,
  Escape cancels a drag, Enter commits, shortcuts never fire while typing.
- **Accessible by default**: contrast checked in both themes, targets at least 32 px, screen-reader
  names on icon-only buttons, no state carried by colour alone, usable at 200 % scaling.
- **Consistent language**: the same verb for the same action everywhere (Publish, Take, Mark, Log,
  Export), one icon set, one confirmation shape.
- **Works offline**: no feature that needs a network fails the show when the network is gone.

# If the plan has to be cut

- **One stage only**: Stage 1. Frame-accurate, synced angles are the difference between a review
  tool and a video player.
- **Two**: Stage 1 + Stage 2. Drawing on the record is what makes the product trusted in a decision.
- **Three**: + Stage 3. Tagged plays and cutups are what a coaching staff keeps using all week.
- Then Stage 5 (capture and storage) before Stage 4 (the tablet client): a pack nobody can build is
  not worth a client nobody can feed.
- Never start Stage 2 before Stage 1; never start Stage 5 before Stage 3. Everything else can be
  resequenced.

# Terms used above

- **Angle** — one camera's rolling recording, with a role, an offset and a place in the wall.
- **Playhead** — the shared point in time every angle is shown at; zero is the newest recorded frame.
- **Mark / marked range** — the in and out points an operator sets on the playhead.
- **Play** — the logged object: data from the game, a marked range, the angles that cover it, its
  drawings and its notes.
- **Cutup** — an ordered sequence of plays with trims, title cards and transitions, saved in the
  library with the filter recipe that produced it.
- **Telestration** — drawing over a frame; a **set** is the collection of strokes for one look.
- **Pack** — a verified offline bundle of video, plays, drawings and notes for the tablet client.
- **Take** — one publish of a look, with the hand-over it arrived on.
- **Node** — a computer that renders one part of the venue from synced show state; a **sync group**
  is a set of nodes that change on the same frame.
- **Key and fill** — the two pictures a broadcast graphic leaves as, combined by a switcher so a
  scorebug can sit over live camera.
