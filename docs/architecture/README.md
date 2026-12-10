# Architecture (C4)

Diagrams are Mermaid, so they render on GitHub and in most IDEs without extra tooling.

1. [System Context](01-system-context.md): who uses the chat server and what it talks to.
2. [Containers](02-container.md): the deployable pieces started by `docker compose up`.
3. [Components / module boundaries](03-components.md): the modular monolith inside `ChatServer.Host`, what each module owns, and how modules may depend on each other.

The decisions behind these views are in [`../adr/`](../adr/). The rules they must uphold are in [`../invariants.md`](../invariants.md).
