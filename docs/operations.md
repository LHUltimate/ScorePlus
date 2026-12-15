# Operations at scale

Stage 8 is one desk: **Control Room → Operations** (card 15). Everything it changes takes effect in
the running console immediately, because it is the same document the console is using.

The desk has six pages. ScorePlus has no operator accounts: anyone at the machine can run the
show, and the audit trail names the computer that made each change.

| Page | What it is for |
| --- | --- |
| Audit | Every score, clock change, backup and rollout, with the machine that did it. Layout takes keep their own record in the Event Log. |
| Failover | This machine's name, its peer, the shared token, the lease, and the written procedure. |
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

- **Two consoles running the same show** use **Failover**: both open the same `.spg`, the primary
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
