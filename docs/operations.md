# Operations at scale

Stage 8 is one desk: **Control Room → Operations** (card 15). Everything it changes takes effect in
the running console immediately, because it is the same document the console is using.

The desk has seven pages:

| Page | What it is for |
| --- | --- |
| Operators | Named accounts with a role and an optional four-digit PIN. The session line says who is signed in and what that role may do. |
| Audit | Every score, clock change, backup, rollout and sign-in, with the operator who did it. Layout takes keep their own record in the Event Log. |
| Failover | This machine's name, its peer, the shared token, the lease, and the written procedure. |
| Backups | Versioned restore points of the show files, each with its SHA-256. |
| Monitor | Every computer, node and display, with the states that matter. |
| Rollouts | Signed node packages, staged one node at a time, with rollback. |
| Rehearsal | The Rehearse / Go live switch. |

## Who changed the score at 19:42?

Audit → type `19:42` → **ANSWER**. The nearest entry within a minute answers, for example
*Score · HOME +6 · now 12→18 at 19:42:37 by Riley (SCORE)*. Choose a category to narrow the
question to `score`, `clock`, `show`, `backup`, `rollout`, `operator` or `device`. The search box
matches the action, the detail and the operator name.

Roles: **Viewer** watches only; **Scorekeeper** scores and runs cues; **Graphics** runs layouts,
video and cues; **Venue** runs the room and the operations desk; **Admin** does everything. A PIN is
stored as a digest, never in clear text, and is a guard against a stray press rather than a
security boundary.

## Failover

1. Install ScorePlus on both machines and open the same show on each.
2. On both, set the machine name, the peer's URL, the listen port (8791 by default), the **same**
   shared token and the lease seconds (8 by default). Save.
3. **START LINK** on both. Both stay signed in; the primary renews its lease and sends the show
   every five seconds.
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
