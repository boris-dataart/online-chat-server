# Web client

The browser UI for the chat server. It is a React 19, TypeScript and Vite single-page app.

- How it is served: [ADR-0016](../../docs/adr/0016-web-client-container.md).
- What it must look like: [spec Appendix A](../../docs/spec.md).

## Run it

**With the full stack:** run `docker compose up --build` from the repo root, then open http://localhost:8081.
- nginx serves this app.
- nginx proxies `/api` and `/hubs` to the chat server.
- Every response carries a strict Content-Security-Policy (`src/frontend/security-headers.conf`): no inline scripts or styles, and only same-origin connections. Keep new code within it.

**For development**, with hot reload:

```bash
docker compose up --build chatserver   # API and hub on :8080
cd src/frontend
npm ci
npm run dev                            # http://localhost:5173, proxies /api and /hubs to :8080
```

`CHAT_API_URL` points the dev proxy at another API, for example `CHAT_API_URL=http://localhost:5080 npm run dev`.

The session cookie is `Secure`. Over plain HTTP it only works on `localhost` (Chrome, Firefox).

## Check it

These are the same steps as the CI `frontend` job:

```bash
npm run lint
npm run typecheck
npm test
npm run build
```

## Layout

```
src/
  api/        fetch wrapper, ApiError (normalises both ProblemDetails shapes), typed Identity API
  auth/       AuthProvider (GET /me on load, 401 → signed out, cross-tab sync), route guards
  realtime/   one SignalR connection per tab (jittered reconnect, session re-check), ReportActivity throttle, hub contract types
  shell/      Appendix A frame: top bar, collapsible rooms/contacts sidebar, centre pane, info panel
  ui/         primitives: Button, TextField, Checkbox, Modal, Menu, Notice, Truncate
  features/   auth (sign in, register, forgot/reset), sessions, profile dialogs
  styles/     tokens.css (design tokens), base.css
  limits.ts   mirror of Limits.cs (a .NET unit test fails if they drift)
```

## Conventions

**Design and layout**
- Take colours, spacing and type from `styles/tokens.css`. Never hard-code a value.
- Presence always pairs a glyph with a text label, never colour alone.
- Long names use `<Truncate>`, and grid and flex children set `min-width: 0`.

**Server and validation**
- The server is authoritative. Client validation mirrors `RegistrationRules.cs` and `Limits.cs` only to save a round trip.
- Map server errors by `code`, never by message text.

**Tests**
- Tests sit next to the code (`*.test.ts(x)`).
- A test that guards an invariant puts its id in the name (`INV24_…`), as in the .NET tests.
