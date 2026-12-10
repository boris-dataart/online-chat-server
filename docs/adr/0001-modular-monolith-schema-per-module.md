# ADR-0001: Modular monolith with one PostgreSQL schema per module

- **Status:** Accepted, 2026-12-10

## Context
The spec targets a moderate scale: 300 concurrent users on one server (spec §1, §3.1), with `docker compose up` as the deployment (§7).
It also asks for strong consistency of membership, bans, file access and history (§3.6).
Microservices would add network hops and distributed consistency problems without any scaling need to justify them.
A single unstructured codebase, on the other hand, would let features couple through the database.

## Decision
- Ship **one deployable** (`ChatServer.Host`) composed of six modules: Identity, Social, Rooms, Messaging, Attachments, Presence.
- Use **one PostgreSQL database with one schema per module**, owned exclusively by that module.
  - Each module has its own `DbContext` with `HasDefaultSchema("<module>")`.
  - Each module keeps its migrations history table in its own schema (`<module>.__ef_migrations_history`).
  - All names are snake_case.
- **No cross-schema foreign keys or queries.** A reference to another module's entity is a plain UUID column. Consistency across modules comes from integration events (ADR-0006).
- Presence has no tables (ADR-0008). Its schema is reserved by its migrations history table, so the module→schema map stays uniform.
- **Migrations run at startup** through `IModuleMigrator`, one per module. Because no FKs cross schemas, the order doesn't matter. Set `Database:MigrateOnStartup=false` to turn this off.

## Consequences
- \+ Module boundaries are physical and testable: ArchTests check the EF model, and IntegrationTests check `pg_constraint` and `information_schema`.
- \+ A module could be extracted later by moving its schema.
- − Cross-module cascades (account deletion, room deletion) are event-driven rather than `ON DELETE CASCADE`, so they need idempotent handlers. A transactional outbox is planned for Phase 2.
- − Startup migrations suit a single instance only. Scaling out would need a separate migration job.
