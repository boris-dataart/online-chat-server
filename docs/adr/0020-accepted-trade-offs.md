# ADR-0020: Accepted trade-offs of the first release

- **Status:** Accepted, 2026-12-11

## Context
`docs/invariants.md` listed 24 "Known gaps". Triage (each gap read against `docs/spec.md` and the ADRs) split them into three groups:
- **Accepted trade-offs**: the spec requires the behaviour, or the cost of closing the gap is higher than its risk at 300 users on one instance. Recorded here, with the condition under which to revisit.
- **Independent fixes** and **coupled changes**: tracked as GitHub issues labelled `gap` (`bucket-2`, `bucket-3`) and linked from the remaining "Known gaps" bullets.

This ADR covers only the first group. It changes no behaviour and supersedes no ADR. It adds a decision record so these items stop looking like unowned bugs.

## Decision
Keep the following as they are. Each entry says why, and when to reopen it. The bullets themselves live under "Accepted trade-offs" in `docs/invariants.md`.

1. **Presence and session events are ephemeral** (`PresenceChanged`, `SessionRevoked`; ADR-0015 §1). They describe live in-memory state, so a replay after a restart would be wrong. *Revisit* if presence ever persists (ADR-0008).
2. **A failed presence publish is logged, not retried.** The web client refetches the presence snapshot on focus, after a reconnect and every 30 s (ADR-0017), so a stale status heals within 30 s for a visible tab. *Revisit* if the 2 s propagation target (§3.2) must hold under publish failures.
3. **A stolen session survives a password change or reset.** Spec §2.2.4 and INV-24 keep other sessions valid until the user revokes them or they expire (ADR-0014). *Revisit* only if the spec changes.
4. **AFK threshold below about 30 s is unreliable.** The spec value is 60 s (§2.2.2); `Presence:AfkThresholdSeconds` accepts 1 to 60 for tests, and the client reports continuous input once per 20 s window. *Revisit* if a threshold under 30 s is ever wanted in production (report on every input or lower the window).
5. **Client IP behind a proxy.** Only the host in `ForwardedHeaders:TrustedProxy` may set the recorded IP. Docker Desktop shows the gateway address; a further proxy in front of `web` shows its own. This is a deployment property, not a code defect. *Revisit* when deploying behind a load balancer (set the trusted proxy chain).
6. **A hub reconnect counts as activity** (`TabConnected`). The spec does not say how a reconnect counts, and the server cannot tell a reconnect from a newly opened tab without trusting a client hint. The effect lasts one AFK window (60 s). *Revisit* if wake-from-sleep showing "online" for a minute is reported as a problem.
7. **The session cookie is always `Secure`** (ADR-0005, ADR-0016). It works on `http://localhost` in Chrome and Firefox; any other plain-HTTP host needs TLS. *Revisit* never for plain HTTP; terminate TLS in front instead.
8. **Email enumeration.** Spec §2.1.2 requires a unique email and no verification, so registration must say that an email is taken (409). Hardening the timing of password-reset requests is pointless while that oracle exists. *Revisit* if the spec adds email verification, then answer registration identically for known and unknown emails.
9. **Member lists are not paged.** `GET /api/rooms/{id}/members` returns at most 1,000 rows (the spec cap, §3.1), about 100 KB. *Revisit* if the cap is raised or the payload shows up in profiling.
10. **A reply to an old message is clickable only when its parent is loaded.** The spec asks only for reply and reference (§2.5.3). Jumping needs an `around` history query and a windowing rework (ADR-0018). *Revisit* if jump-to-original becomes a requirement.
11. **A reply already on screen when its parent is deleted keeps a placeholder until reload.** Deliberate (ADR-0018): a reload shows no quote because the server clears `replyTo` (INV-84).

## Consequences
- \+ Each accepted gap has a reason and a reopen condition; none is mistaken for an unknown defect.
- \+ The remaining "Known gaps" are exactly the ones that have a GitHub issue.
- \- These items still do not meet an ideal. A reviewer who disagrees with one should open an issue and link it from the bullet; this ADR is then superseded for that item only.
