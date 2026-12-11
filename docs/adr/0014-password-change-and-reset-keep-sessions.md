# ADR-0014: Password change and reset do not end sessions

- **Status:** Accepted, 2026-12-11. Amends the list of revocation causes in [ADR-0012](0012-close-hub-connections-on-session-revocation.md).

## Context
Spec §2.2.4 says other sessions "remain valid until the user explicitly logs them out from this screen or they expire naturally". INV-24 repeats it. An earlier assumption (A-4) had a password change revoke every other session and a password reset revoke all of them. That adds a way for a session to end that the spec does not list.

## Decision
- A password change or a password reset updates the password hash and nothing else. No session is revoked and no `SessionRevoked` event is published for them.
- A session ends only by sign-out, by revocation from the Sessions screen, by account deletion (§2.1.5) or by expiring.
- ADR-0012's mechanism is unchanged. Its list of revocation causes loses "password change (other sessions)" and "password reset (all)".
- Sign-in still locks the user row and refuses a password that changed while it was being hashed, so an old password cannot start a session after a reset or change has committed.
- Assumption A-4 is withdrawn.

## Consequences
- \+ Behaviour matches the spec text and INV-24 with no extra assumption.
- \- A stolen session survives a password change or reset until the owner revokes it on the Sessions screen. Recorded under Known gaps in `invariants.md`.
