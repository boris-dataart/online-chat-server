# ADR-0028: Email delivery over SMTP through the Identity outbox

- **Status:** Accepted, 2026-12-11. Builds on [ADR-0015](0015-transactional-outbox.md) (durable events) and [ADR-0006](0006-module-communication.md). Replaces the "Phase 1: logged by the server instead of sent" note in the system context diagram.

## Context
Spec §2.1.4 requires password reset, and the wireframe has a "Send reset link" button, but the spec says nothing about how the link reaches the user. Until now the only `IEmailSender` was `DevEmailSender`, registered in every environment: it kept the message in memory and logged it. A real deployment would have told users "check your email" and sent nothing, and the link it built was a relative path (`/reset-password?token=…`) that no mail client can open.

Constraints: the spec's single-instance, `docker compose up` with no `.env` (INV-90); modules do not reference each other (hard rule 1); the outbox already gives durable, retried, at-least-once delivery to a handler (INV-95 to INV-97); the reset endpoint is anonymous, so it must not tell callers which emails exist (INV-98 limits its rate).

## Decision
- **SMTP through MailKit behind the existing `IEmailSender`.** Every provider (Amazon SES, Postmark, SendGrid, a company relay) and every development catcher (Mailpit) speaks SMTP, so moving between them is configuration, not code. `SmtpEmailSender` connects, authenticates when a user is configured, sends one plain-text message and disconnects. It has no retry logic of its own, and one deadline (`Smtp:TimeoutSeconds`, at most 55) covers the whole send, so a slow relay cannot outlast the 60 s outbox claim.
- **The mail is an outbox row.** `PasswordResetService.RequestAsync` enqueues `PasswordResetRequested` (a durable event in `Shared/Events`) in the transaction that issues the token. Identity's own handler, `PasswordResetRequestedHandler`, builds the message and calls `IEmailSender` when the outbox delivers it, after checking that the token is still live (a retry after an outage must not mail a link that was replaced, used or has expired). The request never waits on the mail server, a provider outage only delays the mail (backoff, then parked as dead after `Outbox:MaxAttempts`, INV-96), and a crash cannot leave a token without its mail or a mail without its token (INV-95). The service deliberately does not call `ModuleOutbox.DispatchAsync()`: the polling dispatcher sends within `Outbox:PollIntervalMs` (1 s), and an inline send would put the SMTP round trip, up to the claim timeout, back into the request.
- **Absolute links.** `Email:PublicBaseUrl` (the web client's origin) is required; the link is `<base>/reset-password?token=<escaped token>`. The token stays in the query string: nginx already keeps query strings out of its access log (ADR-0016).
- **Configuration `Email`, validated at startup:** `Provider` (`Smtp` by default, or `Dev`), `From`, `PublicBaseUrl`, `Smtp:Host | Port | Security (StartTls, Tls, None) | User | Password | TimeoutSeconds`. With `Provider=Smtp` a missing host fails startup with a message that names the key (INV-100). `Dev` is chosen only by `appsettings.Development.json` and the test fixture; it is never the default, so a production deployment cannot fall back to sending nothing without someone writing `Dev` into its configuration.
- **Compose** gets a `mailpit` service (the catcher, UI on `:8025`) and defaults every `Email__*` value to it, so `docker compose up` still needs no `.env` and a developer reads the mail in a browser. For real delivery set `EMAIL_SMTP_*` and `EMAIL_FROM` in `.env`.
- **Tests:** unit tests for option validation and the link; integration tests for the enqueue-then-deliver path, retry through a failing relay, a real round trip through a Mailpit container (read back over its HTTP API), and the startup guard; `compose-smoke.sh` requests a reset and reads the message from Mailpit.

## Alternatives considered
- **Send inside the request.** Simplest, but a slow or down relay makes the endpoint slow or fail, a failure after the token commit loses the mail, and a known email takes much longer than an unknown one (a larger version of the enumeration trade-off, ADR-0020).
- **A provider's HTTP API or SDK (SES, SendGrid).** Ties the code to one vendor for no gain at this scale; SMTP is accepted by all of them.
- **Our own mail server.** Deliverability and IP reputation are an ongoing job. Left to a provider.
- **A generic "send email" event.** More reusable, but nothing else sends mail yet; the specific event keeps the template and the secret inside Identity. Add a general one when a second mail exists.
- **An HTML part and templates.** One plain-text message with one link is the most robust to mail clients; a template engine is not worth it for one mail.
- **Choosing `Dev` from the hosting environment name.** Works, but an environment named `Development` in production would silently send nothing. An explicit key is harder to set by accident.

## Consequences
- \+ Reset mail is durable, retried and off the request path; real delivery and local viewing share one code path; an unconfigured deployment refuses to start.
- \+ The known timing difference between a known and an unknown email shrinks to one small insert (the request no longer includes any mail work).
- − The outbox row holds the reset token in its payload for the retention period (`Outbox:RetentionHours`, 168). A token is single-use and valid for one hour, so a row older than that holds nothing usable, but anyone who can read the database during that hour could read a live token. The same person could already read `identity.users`; the hash-only storage of `password_reset_tokens` is unchanged.
- − Delivery is at least once: a retry after a lost acknowledgement can send the link twice. Both copies are the same single-use link, so the handler takes no inbox marker.
- − Mail leaves within about a second, not synchronously; a dead row (relay down for the whole retry horizon, about 20 minutes with the defaults) needs an operator (logged at Critical, ADR-0023).
- − Production still needs a provider account and DNS records (SPF, DKIM, DMARC) for the sender's domain, or mail lands in spam. That is operations, not code.
