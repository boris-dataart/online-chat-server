# ChatServer.LoadTests

Console harness for the capacity and latency invariants in [`docs/invariants.md`](../../docs/invariants.md).
It doesn't use a third-party load framework (see [ADR-0011](../../docs/adr/0011-testing-strategy.md)).

| Scenario | Guards | Budget |
|---|---|---|
| `ConnectStorm` | INV-01: 300 concurrent users | 0 failed connections |
| `RoomFanout` | INV-02 (1,000-member room), INV-03 | delivery p95 < 3 s |
| `PresenceFlip` | INV-04, INV-30..32 | propagation p95 < 2 s |
| `HistoryScroll` | INV-05: 10,000+ message history | page p95 < 500 ms at any depth |

In Phase 1 every scenario reports **Skipped**, because the endpoints they drive arrive in Phase 2.
A skipped scenario never counts as passed.

```bash
dotnet run --project tests/ChatServer.LoadTests -- --dry-run
dotnet run --project tests/ChatServer.LoadTests -- --base-url http://localhost:8080 --scenario RoomFanout
```
