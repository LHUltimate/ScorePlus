# Operations at scale

Stage 8 is one desk: **Control Room → Operations** (card 15). Everything it changes takes effect in
the running console immediately, because it is the same document the console is using.

The desk has seven pages. ScorePlus has no operator accounts: anyone at the machine can run the
show, and the audit trail names the computer that made each change.

| Page | What it is for |
| --- | --- |
| Audit | Every score, clock change, backup and rollout, with the machine that did it. Layout takes keep their own record in the Event Log. |
| Failover | This machine's name, its peer, the shared token, the lease, and the written procedure. |
| Work Together | Multi-machine live sync: machine name, listen port, shared token and peer URLs. Everything is shared. |
| Backups | Versioned restore points of the show files, each with its SHA-256. |
| Monitor | Every computer, node and display, with the states that matter. |
| Rollouts | Signed node packages, staged one node at a time, with rollback. |
| Rehearsal | The Rehearse / Go live switch. |

## Who changed the score at 19:42?

Audit → type `19:42` → **ANSWER**. The nearest entry within a minute answers, for example
*Score · HOME +6 · now 12→18 at 19:42:37 by Local operator*. Choose a category to narrow the
question to `score`, `clock`, `show`, `backup`, `rollout` or `device`. The search box matches the
action, the detail and the machine name.

The console still offers workspace profiles (Full, Scorekeeper, Graphics, Cues) in Preferences;
they hide desks, they do not identify a person.

## Failover

1. Install ScorePlus on both machines and open the same show on each.
2. On both, set the machine name, the peer's URL, the listen port (8791 by default), the **same**
   shared token and the lease seconds (8 by default). Save.
3. **START LINK** on both. The primary renews its lease and sends the show every five seconds.
4. Pull the primary. The backup waits for the lease to expire, then promotes itself and publishes
   from the show it already holds. Time the switch during a rehearsal and write the seconds down;
   if it is over 15 s, shorten the lease.
5. When the old machine returns, open it as a backup and press **HAND BACK** on the live one before
   taking the lease there. Only one machine publishes at a time — the lease is what decides.

Heartbeats and show snapshots are signed and sealed (AES-GCM) with the venue token, so a stray
program on the LAN cannot promote itself or read the show. The link is a shared-secret channel, not
a certificate-based one: use a token nobody outside the venue knows.

## Work Together

Work Together keeps the whole production in sync across several control machines: the game and
clock, layouts and displays, the Live Switch and its on-air takes, the Show page cues and macros,
the venue, the media library and camera routes, the live camera switch, and the preview choices in
every preview window. Every machine sends and receives every part automatically, so any desk can
run any part of the show and every operator sees the same preview.

1. Install the same ScorePlus build on each machine and open the same `.spg` on each (or let the
   first exchange bring the show across).
2. On every machine open **Control Room → Operations → Work Together**.
3. Give every machine the **same shared token**, a unique **Machine name**, and a free **listen
   port** (8792 by default).
4. Set **PEERS** to the other machines, one full URL per line or separated by commas. Use the
   Tailscale IP address (for example `http://100.64.0.12:8792`) or the MagicDNS name (for example
   `http://desk-b.tailnet.ts.net:8792`). If there are three or more machines, list every peer; a
   change also travels through any linked machine to the others.
5. Tick **Work Together on for this machine** and press **SAVE SETTINGS**. Allow the listen port
   through Windows Firewall on each machine.
6. The status line shows the port, how many peers are online and the last sync time. **SYNC NOW**
   sends the current show at once. Edits go out as soon as they are made (within a fraction of a
   second); a periodic check catches anything missed by the instant path. A running clock keeps one
   owner: the machine that started or last changed the game sends the ticks, and other machines
   follow without sending their own tick back.

Every exchange is sealed and signed with the shared token. Higher logical versions win; equal
versions use the machine id as a stable tie-break, so machines settle on the same show after a
network drop or a machine rejoining. A network drop never clears a machine's local show. The
link listens on all interfaces, so it works on a LAN, Tailscale or any other VPN. Library entries,
playlists, camera slots, routes and tags are shared, but the media files themselves are still a
per-machine file store: copy added files to the other control machines, or add them as output
nodes when you only need them to render.

Work Together does not sync these local parts:

- Review library data: logged plays, cutups, saved filter views, analyst reports, publish history,
  review packs and published clips (`review/<game>.json` and cutup outputs).
- Drawing sidecars (`annotations/*.annotations.json`) and the presenters, active selection and
  drawing state of open review windows.
- Replay desk files: Replay Booth wall/camera layout and offsets, frame rate and sequences
  (`replay-booth.json`, `replay-sequences.json`), and Replay Switch pages (`replay-switch.json`).
- Preferences and keybinds (`preferences.json`, `keybinds.json`): theme, interface colors, hints,
  remote password and port, operator lock, update feed, recording intervals, annotation shadow and
  replay switch animation/video settings.
- Operations state (`operations.json`): failover, rehearsal, audits, backups/rollouts, Work
  Together settings and `collab-state.json`; autosaves, logs and local backups.
- Talkback pages and peer list (`talkback.json`, `talkback-peers.json`), Stream Studio/provider
  settings (`streams.json`), and the Multiview wall layout (`multiview-wall.json`).
- Hardware and capture-device bindings, local output windows and headend state, the phone remote
  and HTTP API state, data-feed and League Cloud settings, and open-window/layout state.
- The media and recorded replay files themselves: only library entries and paths sync, so copy the
  files to the other machines or use output nodes when they only need to render.

## Review library (Stage 3)

Open the Review Library from the **REVIEW LIBRARY** card in the Control Room, or from the
**Plays**, **Cutups** and **Reports** buttons in Replay Switch. The same game's library is shared
with the Replay Booth and the phone remote, so a play logged from any surface appears on the others.

1. **Log a play.** Press **Log Play** in Replay Switch (it logs the current play at once), **● Log
current play (F9)** in the Review Library, or F9 in the console; or press **Log Play** in the remote
page's **PLAY LOG** card. The record captures the live score,
   clock word, period, down, distance, possession, selected player, custom stats and the marked
   replay range. Correct it in the PLAYS editor and press **Update play** (Ctrl+Enter) or **Delete
   play** (Delete). Its clip, drawings and position in cutups stay when you correct it.
2. **Filter and save a view.** Set fields in the PLAYS filter row (team, player, type, down,
   distance, zone, hash, period, score situation, rating, tag, dates, has clip/drawing, free-text
   search). Tick **Match any** for OR instead of AND. Type a name and press **Save view**; pick a
   saved view from the drop-down to restore it. A filter with no matches keeps the previous result
   and says so.
3. **Build a cutup.** On the CUTUPS tab press **New cutup**, then add a selected play, all filtered
   plays, a title card or a section break. Select a play entry and press **Apply trim to selected** to
   trim its head or tail. Set **TRANSITION** and seconds, then **Apply transition**. To make a recipe,
   set the PLAYS filter, press **Copy current filter to recipe**, tick **Recipe-driven**, then press
   **Rebuild from recipe** after more plays are logged.
4. **Publish.** With a cutup selected press **Publish video…**, **Publish annotated video…** or
   **Publish review pack…** and choose the output file. Publishing checks every play's clip first; a
   missing clip or a trim that removes the whole clip refuses and names the play. Video needs ffmpeg
   (install it once from Stream Studio or set its path in Preferences). The review pack is a zip with
   `manifest.json`, `cutup.json`, `report.html`, per-play drawing sidecars and `README.txt`. Each
   publish is listed under **PUBLISH HISTORY**.
5. **Reports.** On the REPORTS tab press **Analyst report (current filter)** or type an opponent and
   press **Pre-game sheet**. The preview follows the selected theme; **Save HTML…** writes the
   printable report and **Open in browser** opens it for printing or PDF. The report lists the
   filters that produced every table.
6. **Phone remote.** Open the remote page and use the **PLAY LOG** card to log the current play,
   edit a play, press **Update selected**, or delete it; the desktop Review Library updates at once.

The library is saved per game at `%LOCALAPPDATA%\ScorePlus\review\<game>.json`, with a last-good
`.bak` copy beside it. b1.3 marked replays migrate into the play log once and keep their tags,
rating, clock, period, score and clip path.

## Backups

**BACK UP NOW** copies the game file (when one has been saved), the design, the venue document and
this operations document into a dated point, with a digest for every copy. **RESTORE** puts a point
back and takes a *Before restore* point first, so a restore can itself be undone. **PRUNE** keeps
the newest N points and deletes the rest.

## Rollouts

A rollout needs the package's SHA-256. **CREATE PLAN** signs it with the venue token and lists every
enabled node. **STAGE** readies the package without touching a screen. **REPORT OK / REPORT
FAILURE** records each node's result; the first failure pauses the whole rollout and names the node.
Fix it, then **RESUME**, or **ROLL BACK ALL** to take the package out of the building — nodes that
never installed it return to pending.

## Rehearsal

**REHEARSE** runs the show exactly as it will run: cues, macros, transitions, hand-overs, storyboard
scenes and live takes. Every publish is held and listed, and the audience output keeps what was
already on air. The status bar reads `REHEARSAL · n held · no audience output`. **GO LIVE** publishes
normally again and keeps the held list for the debrief.

## Monitoring

Every heartbeat is compared with the clock: a node with no report for thirty seconds reads
offline, one that reported late reads stale, and one that reported an error says what failed. A node
that still exists in the venue file is never counted healthy just because it is listed. The page
refreshes every two seconds.

## Keeping two machines in sync

There are two different jobs, and they use two different things:

- **Several control consoles working on one show** use **Work Together**: every machine sends its
  every part of the production to the peers and receives theirs, so any desk can run any part of the
  show. It uses explicit peer URLs and a shared token, so Tailscale or another VPN is enough.
- **Two consoles mirroring one live show** use **Failover**: both open the same `.spg`, the primary
  holds the lease and sends the show to the backup, and either can take over.
- **A console and output nodes** use **Venue → Nodes**. A node is another PC that renders the
  displays (`ScorePlus.exe --node --port 8098 --name "Ribbon"`). Add its address once. From then on
  every layout, brand, storyboard, sponsor, venue and referenced media change is pushed to every
  enabled node automatically, about two seconds after the edit stops; **Send package** is still
  there for a manual push. A node that was offline when a change was made receives the current
  content when it rejoins and the next edit is saved, or as soon as **Send package** is pressed.
  The nodes tab's status line reports the last
  automatic sync, and **Verify sync** asks every node for the signature of what it actually holds
  and names any difference: displays, layouts, items, the transition libraries and their files.

So a new layout made on the control machine is on the other machine's screens without copying a
file. The `.spg` is only needed to move the *game* to a second control desk.

## How a game travels between people

A **`.spg`** file is the show. **Save Game** writes one document holding the game state, the design
(every display and layout it was using, including the transition and video-transition libraries,
layout-pair videos, per-score animation timing and the brand, storyboard and sponsors) and the venue
document (devices, fixtures, cues, moments, zones, wayfinding boards, timecode and integrations).
Opening it on another machine restores that game, that artwork and that venue — which is exactly how
a game is sent to somebody else: send them the `.spg`, they press **Open Game**, and they are looking
at your show. A `.spl` carries one layout and a `.spd` carries one display (its layouts, automation
rules and broadcast raster).

What does **not** travel in a `.spg`:

- **Operations settings** (failover token, backups, rollouts, the audit trail) and the **media
  library**. Those are per-machine files; copy them deliberately when you are setting up a second
  machine, not by accident. The `.spg` keeps the paths to referenced images, videos and sounds. A
  **node** receives those files automatically in its content package; a second **control desk**
  needs the media library copied, or the same files at the same paths, before the artwork can play
them.

So: send the `.spg` to move the show to another control desk, or add that desk as a **node** if it
only needs to render the displays. There is nobody to log in: opening the game is the whole step.
