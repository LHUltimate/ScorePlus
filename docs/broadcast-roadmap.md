# ScorePlus Broadcast Roadmap

A research-backed plan for the hardware and software workflows used around NFL, college football
(CFB), NBA and MLB broadcasts and venue shows. The plan is split into **3 massive stages**.

> **Research note.** The live web tools were unavailable while this file was written (the research
> subagent and direct page reads failed repeatedly). The vendor, league and workflow descriptions
> below come from established broadcast-industry knowledge and should be checked against current
> vendor documentation and league game-day rules before buying equipment or making a public claim.
> Team, league and rightsholder technology changes every season. Vendor names are examples, not
> endorsements, and a given league may use none, some or several of them at a venue.

> **Vocabulary used in this plan.** A **feed** is a named output or bundle of sources (for example
> MASTER A and MASTER B). A **source** is a clip, camera, replay or other input that can be routed
> to a scorebug video box or a switching bus; "tags" are retired as a user-facing term. **PGM**
> (programme bus) is the correct short form, not "PRGM". Timecode frames are zero-based
> (`0..fps-1`), so 240 fps runs `:000` to `:239` and rolls to `:000` on the next second.

---

## Stage 1 — Broadcast Core: Cameras, Replay, Routing, Timecode and Audio

**Goal:** make ScorePlus a complete, frame-accurate live production core for one venue or a
multi-venue show: capture, replay, switching, intercom, timecode, audio and media management.

### What the leagues and their broadcast partners use

- **NFL.** Regular-season and playoff games are produced by the rightsholders (CBS, Fox, NBC,
  ESPN/ABC, Amazon Prime Video, and NFL Network for NFL-owned properties), usually from large
  production trucks or a broadcast compound. Replay assist and centralized officiating review
  connect venue feeds to league operations. Hawk-Eye Innovations is associated with NFL replay
  assist. Venue shows use separate game-day control rooms, not the broadcast truck.
- **CFB.** Games air on ESPN/ABC, CBS, Fox, NBC and conference networks. Conferences run replay
  command centers, and **DVSport** is widely associated with college football instant replay.
  Broadcast trucks and conference review rooms commonly use EVS and Evertz replay systems.
- **NBA.** Games air on ESPN/ABC, TNT Sports and NBA TV. The **NBA Replay Center** in Secaucus,
  New Jersey, reviews multi-camera feeds for officials, and Hawk-Eye provides automated
  officiating technology. Arenas add center-hung and courtside LED displays plus show control.
- **MLB.** Games air on Fox, ESPN, TBS, MLB Network and Apple TV+. The **MLB Replay Operations
  Center** in New York reviews plays, and Hawk-Eye supplies tracking and automated ball-strike
  technology at ballparks. Broadcast compounds and mobile units use EVS/Evertz-style replay and
  routing.

These are league and rightsholder examples. A specific venue's inventory changes by season and
contract, so verify exact deployments before planning an integration.

### Hardware classes

- **Cameras and slow motion:** broadcast cameras such as Sony HDC-3000/4300/5500-series, Grass
  Valley LDX, Ikegami and Panasonic systems, with camera control units and fiber/coax transport;
  high-frame-rate and super slow-motion cameras such as Phantom Flex4K and Vision Research
  systems; robotic and POV cameras for fixed angles; 240 fps and higher capture is a common
  request for replay and officiating detail.
- **Replay and slow-motion servers:** EVS XT-VIA/XS-VIA with LSM-VIA and IPDirector; Evertz
  DreamCatcher; Grass Valley K2 Summit and Kayenne/Karrera replay tools; Sony PWS-4500; dedicated
  hardware replay controllers and jog/shuttle panels.
- **Production switchers and routing:** Grass Valley Kayenne/Karrera/K-Frame, Ross Ultrix and
  Carbonite, Sony MVS, Blackmagic ATEM for smaller shows; Evertz and Imagine Communications
  routers; SMPTE ST 2110/IP and 12G-SDI plants.
- **Timecode and reference:** Evertz and AJA timecode generators, GPS/PTP references, genlock and
  black-burst distribution; LTC/MTC readers and embedded timecode in SDI/VANC.
- **Audio:** Calrec, DiGiCo, Lawo or Studer broadcast consoles; wireless microphone systems from
  Shure and Sennheiser; MADI/Dante/AES67 transport and audio-follow-video routing.
- **Communications and tally:** Riedel Artist/Bolero, Clear-Com Eclipse/FreeSpeak and Green-GO
  intercom; camera tally, return video and GPIO triggers.

### Software features

- Replay clip management (mark in/out, metadata, playlist, highlight packages), jog/shuttle and
  variable-speed playback, multi-angle sync, transfer to editing and social teams, and archive.
- Production switcher macros, scenes, multi-viewer layouts, remote panels and IP control.
- Media asset management and shared storage for clip ingest, logging and archive; remote/cloud
  production control (for example Grass Valley AMPP and EVS LiveCeption-class workflows).
- Graphics and scorebug engines (Ross XPression, Vizrt, Chyron, and similar) driven by game data
  and timecode.
- Intercom, tally and show-control integration over Ethernet, serial, GPIO and IP protocols.

### ScorePlus Stage 1 deliverables

- Synchronized multi-camera recording with per-camera frame rate up to **240 fps**, 3-digit frame
  fields (`:000`–`:239`), and venue timecode chase (MTC/LTC/wall clock). *(Delivered in b1.3;
  Stage 1 completion made LTC parsing FPS-aware up to 240 fps with drop-frame support and aligned
  the chase clock to the venue rate. Broadcast Core's venue display trims the extra leading zero
  on three-digit frame fields.)*
- **Replay Switch automatic clipping:** on-air start to off-air/clear, export a media file and add
  it to the replay library when Auto Clip is on. *(Delivered in b1.3; refined in Broadcast Core
  Stage 1 to track on-air spans across pauses and scrubs, snap spans to camera frames and export
  them in played order. A single span keeps its audio sidecar; a multi-span clip is video-only.)*
- **Feed Manager:** named Master feeds (MASTER A, MASTER B), regular feeds and PGM buses; manage
  sources, assign them to clips and boxes, and send a feed or source to PGM. *(Delivered in b1.3.)*
- Hardware panels, replay controllers, macro pads and switcher protocols already exposed through
  the production switcher console; add vendor replay-controller mappings and validation.
  *(Delivered in Broadcast Core Stage 1: Generic USB HID, EVS LSM-VIA, Evertz DreamCatcher, Sony
  PWS-4500 and Grass Valley K2 profiles with required-action and connected-device validation.
  Vendor button tables are templates to verify against the controller manuals; no hardware test
  was run.)*
- Frame-clock distribution, genlock status, timecode drift alarms and redundant recording paths.
  *(Delivered in Broadcast Core Stage 1: live per-camera clock drift/genlock rules, configurable
  warn/alarm thresholds, and a per-camera mirror recording path in Camera Settings. Camera clock
  drift uses capture frame timestamps and the configured clock offset; live hardware was not
  tested.)*
- Reference clock and latency budget for each output path (camera to replay, replay to PGM, PGM to
  stream/videoboard). *(Delivered in Broadcast Core Stage 1 in the **Broadcast Core** window:
  venue timecode, editable genlock source, four persisted latency budgets and live readings from
  capture age and last frame render time. Hops with no sensor show NOT MEASURED; Stage 1
  completion gates PGM → videoboard on an active venue channel/Program output, labels render-timer
  readings as render proxies, and shows frame-clock distribution status as a software reference
  only.)*

**Stage 1 status (b1.3):** software deliverables are implemented and covered by build plus core
tests, including the latest FPS-aware LTC/MTC drop-frame parsing, chase clock alignment, gated
PGM → videoboard latency and frame-clock status line. The Broadcast Core window and Control Room
card were not visually inspected; mirror recording, pause/scrub Auto Clip, replay-controller
profiles and hardware genlock/black-burst distribution were not tested with live cameras,
timecode sources or controller hardware. Stage 1 still needs a full game recording with real
cameras, timecode and a controller before Stage 2 depends on it.

---

## Stage 2 — Venue Show Control and LED Videoboards (Jumbotrons, Ribbons and Arena Displays)

**Goal:** drive every venue screen from the same show state as the broadcast: jumbotrons, LED
ribbons, courtside rings, scoreboards, entrance tunnels and concourse displays.

### What the leagues use

- **NFL and CFB:** large end-zone or corner videoboards and ribbon boards in stadiums, plus
  auxiliary scoreboards. Colleges often run Daktronics or Samsung LED systems with dedicated
  game-day show-control operators. League and conference game-day rules govern what live action,
  replays, sponsor tags and animations may be shown on venue boards.
- **NBA:** center-hung videoboards, courtside LED rings and arena fascia; quick replay packages,
  player intros, sponsor rotations, shot clocks and scoreboard data. Arenas commonly use
  Daktronics or Samsung LED systems and a separate show-control room.
- **MLB:** large outfield videoboards, ribbon boards and auxiliary displays; in-game stats,
  out-of-town scores, sponsor reads, replays and fan prompts. Ballparks also use LED systems from
  Daktronics, Samsung and other vendors.

### Hardware classes

- **LED displays:** Daktronics, Samsung XFA/IF/IVC-class LED cabinets, Absen and other fixed or
  modular LED systems; different pixel pitches for close ribbon boards and long-throw
  jumbotrons.
- **LED processing:** Brompton Tessera, NovaStar and similar processors; video wall controllers;
  signal distribution, fiber extenders, genlock and failover switchers.
- **Scoreboards and game clocks:** Daktronics All Sport, Nevco, OES and similar scoring
  controllers; shot clocks, game clocks, horn and timing interfaces.
- **Media servers and show playback:** disguise, Green Hippo and similar media servers; DMX/Art-Net
  lighting and effects controllers; relay and GPIO interfaces.

### Software features

- Show-control playlists and cue stacks that combine video, stills, scoring data, animations,
  lighting, audio and sponsor rotations.
- LED mapping and canvas tiling (wide boards, curved ribbons, multi-face center-hung displays),
  pixel-accurate preview, scheduling and day-to-day content curation.
- Game-clock/scoreboard data integration and operator panels for score, clock, period, timeout and
  sponsor triggers.
- Failover from show control to a safe card or offline slate; preview/program separation; rights
  and compliance gates for league-mandated content restrictions.

### ScorePlus Stage 2 deliverables

- **Venue Canvas:** arbitrary LED and ribbon outputs with mapping, rotation, pixel aspect correction
  and 4K/8K-style tiled surfaces, built on the existing venue channel and display model.
  *(Delivered in b1.3: `VenueCanvas`/`VenueCanvasRules` in `VenueStage2.cs` and the Control Room
  **VENUE CANVAS** window. Canvases save in `venue.json` and bind to venue channels. The canvas
  mapping (size, rotation, pixel aspect, tiles and mapping) is applied to the real output picture
  through `VenueCanvasPresenter` (see the Stage 2 follow-up below).)*
- **Show Control:** cue lists tying layouts, media clips, live video, lighting/venue devices and
  audio into one rundown; operator preview and one-button GO.
  *(Delivered in b1.3: `ShowRundown`/`ShowControlRunner` and the **SHOW CONTROL** window;
  cue lists save in `venue.json`.)*
- **Game-day data bridge:** scoreboard and shot-clock inputs (serial/IP/GPIO) into layouts and
  feeds; venue timecode and shot clocks on every screen.
  *(Delivered in b1.3: `GameDayBridgeRules`, `GameDayBridgeRuntime` and the **GAME-DAY BRIDGE**
  window; serial/TCP/UDP/GPIO line inputs feed hardware snapshots, `{{VENUE_TIMECODE}}` and
  `{{SHOT_CLOCK}}` bind on layouts.)*
- **Safety and compliance:** emergency/takeover overrides on every channel, sponsor rotation
  limits, "safe" fallback content, and a league-rules checklist before a board goes live.
  *(Delivered in b1.3: `VenueComplianceRules`, `LeagueRuleProfiles`, the **SAFETY & COMPLIANCE**
  window, sponsor limits enforced by `VenueEngine`, and safe fallback on every enabled channel.)*
- **Redundancy:** dual playback machines, automatic output failover, health monitoring for
  processors and channels, and offline content caches.
  *(Delivered in b1.3: `VenueRedundancyRules`, `VenueOfflineCacheRules`, the **VENUE REDUNDANCY**
  window and `VenueRedundancyRuntime`, which monitors with the show.)*

**Stage 2 status (b1.3):** software deliverables are implemented and covered by build plus core
tests, including the follow-up that maps canvas geometry onto the real output picture. The five
Stage 2 windows and layouts were not visually inspected. Serial/TCP/UDP listeners, GPIO contacts,
LED processors, playback machines, live output failover and the canvas-mapped output were not
tested with real hardware. Stage 2 still needs a venue output test with real LED processors and
boards before Stage 3 depends on it.

**Stage 2 follow-up (delivered in b1.3):** the venue canvas geometry (size, rotation, pixel
aspect, tiles and mapping) now reaches the real output picture. `VenueCanvasRules.Map` lays out
the layout on the corrected unrotated board (`WidthPx*PixelAspect` by `HeightPx`) with Fill, Fit,
Crop or Tile placements, then rotates and scales it into the canvas output raster.
`VenueCanvasPresenter` (desktop) captures the live source and paints the mapped frame: it wraps
the audience output (`OutputWindow`, which takes the venue store and channel id), the Live
Channel preview and stream frames (`LiveChannelWindow`), and node output (`NodeWindow`, using the
`venue.json` from its content package). The output raster and mapping update when the venue store
saves (including a Work Together `venue` update). The output path is the PC video output
(HDMI/DisplayPort or an SDI converter) wired to the LED processor's video input; direct processor
network protocols (for example NovaStar or Brompton) are not required for a board or channel to
reach the LEDs and are not planned. The mapped output was not visually inspected or tested on
real LED hardware.

---

## Stage 3 — League Operations, Officiating, Data, Remote Production and Fan Workflows

**Goal:** connect venue and broadcast operations to officiating review, tracking data, remote
teams, fan displays and multi-venue administration without losing sync or auditability.

### What the leagues use

- **Centralized replay and officiating:** the NFL's Art McNally Gameday Central in New York and
  replay-assist workflows; conference replay command centers in college football (DVSport and
  multi-feed review systems); the NBA Replay Center in Secaucus; the MLB Replay Operations
  Center in New York. These workflows depend on synchronized multi-angle feeds, frame-accurate
  controls, encrypted transport, audit trails and clear operator roles.
- **Tracking and analytics:** NFL Next Gen Stats, NBA player/ball tracking (for example Second
  Spectrum, now part of Genius Sports), MLB Statcast and Hawk-Eye, and college football analytics
  feeds. Data feeds drive broadcast graphics, officiating tools, team analytics and fan products.
- **Remote and distributed production:** remote integration (REMI) trucks, cloud clipping and
  editing, remote commentary, and distributed production over low-latency IP; federated
  multi-venue operations for leagues and conferences.
- **Distribution and fan surfaces:** league/team apps, venue boards, broadcast and streaming
  graphics, highlight packages, social clips, and tablet review tools for coaches and officials.

### Software features

- Review consoles with frame stepping, multi-angle sync, drawing/telestration, play logging,
  tagging by play/period/clock, secure share links and exportable reports.
- Automated highlight detection and clipping, cloud-linked clip libraries, rights metadata and
  publish approvals.
- Role-based access, audit logs, retention and chain-of-custody for official review and media.
- Venue and league dashboards for device health, feed status, timecode agreement, recording
  retention and show compliance.

### ScorePlus Stage 3 deliverables

- **Officiating Review Workspace:** multi-angle synced review with frame-accurate marks, protected
  evidence export, reviewer roles and an audit trail that can connect to centralized replay
  centers through a controlled gateway.
- **Data Overlay Engine:** ingest tracking, scoreboard and league data feeds; bind data to layout
  fields with validation, source timestamps and an on-screen confidence indicator.
- **Auto Highlights and Publishing:** automatic clips from replay/PGM events, metadata and rights
  tagging, review-and-approve queue, and export to social/stream/archive targets.
- **Multi-Venue Cloud Operations:** federated venue registry, shared show packages, remote
  collaboration and failover journals (build on Work Together, Stage 5 House and Touchline),
  with strong authentication and offline recovery.
- **Compliance and Reporting:** league rule profiles, content hold/blackout controls, retention
  policies, incident logs and post-game operations reports.

### Delivered in b1.3 (software)

- **Officiating Review Workspace:** `OfficiatingWorkspace.cs` with reviewer roles, multi-angle
  synced cases, frame-accurate marks, senior decisions with rule references, SHA-256 evidence
  manifests (optional HMAC signature) with verification, and a signed gateway outbox. Desk:
  `LeagueOpsWindow` OFFICIATING page.
- **Data Overlay Engine:** `DataOverlay.cs` with key/value feed ingest, validation rules, source
  timestamps, stale detection and age-decayed confidence. Layout tokens `{{DATA:KEY}}`,
  `{{DATA_CONFIDENCE}}` and `{{DATA_CONFIDENCE:KEY}}` are resolved in `ScoreboardTemplates.Bind`.
- **Auto Highlights and Publishing:** `AutoHighlights.cs` with play/event detection, rights tags,
  approve/reject queue, and export of approved clips plus manifests to Social, Stream and Archive
  folders. Desk: HIGHLIGHTS page.
- **Multi-Venue Cloud Operations:** `Federation.cs` with shared show package manifests and
  verification, request signing with skew/replay checks, mergeable failover journals and offline
  recovery snapshots, built on the House venue registry and Work Together. Desk: FEDERATION page.
- **Compliance and Reporting:** `ComplianceReporting.cs` with league rule profiles, scoped
  holds/blackouts, incident log and post-game HTML operations reports. Desk: COMPLIANCE page.
- **Persistence and sync:** `LeagueOpsStore` saves `league-ops.json` with `.bak` recovery and
  audit history; Work Together carries the document in the `windows` section. Tests are in
  `tests/Scoreboard.Core.Tests/Stage3LeagueOpsTests.cs`.
- **Not yet proven:** the new window/pages were not visually inspected. No central replay center,
  tracking/league feed provider, social/stream destination or remote venue was contacted; the
  gateway, package exchange and authentication code is not wired to live network transports.

---

## Cross-Stage Sequencing

| Stage | Primary buyer | Core outcome | Main dependencies |
| --- | --- | --- | --- |
| 1 — Broadcast Core | Venue broadcast manager / replay operator | Frame-accurate capture, replay, PGM, feeds and timecode | Camera capture, storage, hardware panels, switcher protocols |
| 2 — Venue Show Control | Game-day show producer / arena ops | Every LED screen driven from one rundown and show state | Venue outputs, scoreboard inputs, LED processors, compliance rules |
| 3 — League Operations | League/conference ops, officiating, remote production | Synced multi-venue review, data, highlights and governance | Stage 1 feeds, secure network, role/audit model, data providers |

**Stage gates:** Stage 1 should be proven with real cameras and a full game recording before Stage 2
claims a synchronized LED show; Stage 2 should prove output failover and game-clock integration
before Stage 3 depends on those feeds for officiating or league reporting. Every stage must keep
network security, least-privilege access, offline fallback and an honest hardware test record.

---

## Reference starting points (verify before use)

- EVS — https://www.evs.com/
- Evertz — https://www.evertz.com/
- Grass Valley — https://www.grassvalley.com/
- Ross Video — https://www.rossvideo.com/
- Vizrt — https://www.vizrt.com/
- Chyron — https://www.chyron.com/
- Daktronics — https://www.daktronics.com/
- Samsung Visual Displays — https://www.samsung.com/us/business/displays/
- Brompton Technology — https://www.brompton.tech/
- NovaStar — https://www.novastar.tech/
- Hawk-Eye Innovations — https://www.hawk-eye.com/
- DVSport — https://www.dvsport.com/
- Riedel — https://www.riedel.net/
- Clear-Com — https://www.clearcom.com/
- Calrec — https://www.calrec.com/
- Lawo — https://www.lawo.com/
- NFL Game Operations / replay — https://operations.nfl.com/
- NBA Replay Center — https://official.nba.com/
- MLB Replay / Statcast — https://www.mlb.com/
- NCAA / conference replay rules — https://www.ncaa.org/
