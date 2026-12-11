# ChatServer.LoadTests

Console harness for the capacity and latency invariants in [`docs/invariants.md`](../../docs/invariants.md).
It doesn't use a third-party load framework (see [ADR-0011](../../docs/adr/0011-testing-strategy.md)).

Each scenario drives a **live server** the way a browser does: it registers users over HTTP, signs in (session cookie),
and connects to the SignalR hub at `/hubs/chat`. Latency is measured on one monotonic clock, in the harness process.
A scenario that measures nothing, loses a delivery or exceeds its budget reports **Failed**; the process then exits 1.

| Scenario | Guards | What it does | Pass criterion |
|---|---|---|---|
| `ConnectStorm` | INV-01 | 300 users sign in and open a hub connection **at the same moment**, then hold for `--duration-seconds` | every connection opens, answers a hub call and is still open after the hold; reports sign-in→connected p50/p95 (no latency budget in the spec) |
| `RoomFanout` | INV-02, INV-03 | 1,000 members in one public room, 300 connected and subscribed; 5 senders post 1 msg/s for `--duration-seconds` | member count is 1,000; every recipient gets every message; send→receive **p95 < 3 s** |
| `RoomUnreadFanout` | INV-02, INV-03, INV-83 | the same full room, but the connected members do **not** join its conversation (they look elsewhere); 5 of them view the room (joined) and 5 senders post 1 msg/s for `--duration-seconds` | every non-viewing member is pushed `UnreadChanged` after the last message; at most one push per member per second (a push per message would be 5×); no push to a viewer; message→push **p95 < 3 s**, measured from the oldest message the member had not yet been told about |
| `PresenceFlip` | INV-04, INV-30..32 | 20 flippers, each a friend of ~50 connected watchers; offline/online rounds, then online→AFK and AFK→online | every watcher is told every change; change→notification **p95 < 2 s** |
| `PresenceWave` | INV-04, INV-02 | one full 1,000-member room; `--users` minus `--wave-watchers` connected members go offline together, then reconnect together; stable watchers measure | every watcher is told every change; change→notification **p95 < 2 s** |
| `HistoryScroll` | INV-05 | 10,000 messages in one room; 5 readers page back 50 at a time with the `before` cursor to the first message | each message seen exactly once, newest first; page **p95 < 500 ms**, and the deepest 10% of pages must meet it on their own |

The page budget (500 ms) is a harness choice, not a spec number: spec §3.2 only asks that history stay "usable".

```bash
dotnet run --project tests/ChatServer.LoadTests -- --dry-run     # validates options, prints the plan (CI)
docker compose -f docker-compose.yml -f docker-compose.loadtest.yml up --build --wait   # the stack the harness targets, on :8080
dotnet run --project tests/ChatServer.LoadTests --configuration Release
dotnet run --project tests/ChatServer.LoadTests --configuration Release -- --scenario RoomFanout --duration-seconds 30
```

The override `docker-compose.loadtest.yml` sets `RateLimiting__Enabled=false`. The harness registers and signs in every user from one
address, which the per-IP limits on authentication endpoints (ADR-0029 §1, ADR-0026) would refuse with 429. Never use it for a deployment.

| Option | Default | Meaning |
|---|---|---|
| `--base-url` | `http://localhost:8080` | server under test |
| `--users` | 300 | connected users (INV-01); also the connected members in `RoomFanout` and the watchers + flippers in `PresenceFlip` |
| `--room-participants` | 1000 | `RoomFanout` room size (≤ 1,000, INV-02) |
| `--history`, `--history-readers` | 10000, 5 | `HistoryScroll` size (≥ 10,000, spec §3.2) and concurrent readers |
| `--duration-seconds` | 120 | `ConnectStorm` hold; `RoomFanout` send window |
| `--senders` | 5 | `RoomFanout` posters |
| `--flippers`, `--presence-rounds` | 20, 5 | `PresenceFlip` shape |
| `--wave-watchers` | 20 | `PresenceWave`: stable connected observers (the other `--users` minus this reconnect at once) |
| `--afk-threshold-seconds` | 60 | **must equal the server's `Presence:AfkThresholdSeconds`**; the AFK flip is timed from the moment this threshold elapses |
| `--scenario` | all | repeatable; one of the six names |

Every run creates fresh users and rooms (names carry a random run id), so it can be repeated against the same database.
The accounts and rooms stay behind; use `docker compose down --volumes` to reset. A full run takes about ten minutes, the
AFK step alone idles for the AFK threshold.

`RoomUnreadFanout` does not issue the `GET /api/messaging/unread` that a real client makes after each push, and it does not gate on server CPU: watch `docker stats` of the `chatserver` container while it runs (ADR-0032 records the figures).

Not covered: attachments, DMs, and several tabs per user under load.
