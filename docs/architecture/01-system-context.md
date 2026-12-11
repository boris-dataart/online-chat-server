# C4 Level 1: System Context

```mermaid
C4Context
    title System Context: Online Chat Server

    Person(user, "Chat user", "Registers, chats in rooms and DMs, shares files. Up to 300 online at once, often in several tabs.")
    Person(admin, "Room owner / admin", "Moderates their rooms: bans, removals, admin rights, deletion.")

    System(chat, "Online Chat Server", "Classic web chat: rooms, personal messages, contacts, presence, attachments, persistent history.")

    System_Ext(mail, "SMTP relay", "Password-reset links, sent from the Identity outbox. Mailpit in docker compose, a provider relay in production (ADR-0028).")
    System_Ext(xmpp, "Jabber / XMPP clients and federated servers", "Deferred (spec §6, ADR-0010).")

    Rel(user, chat, "Uses", "HTTPS + WebSocket (SignalR)")
    Rel(admin, chat, "Moderates", "HTTPS")
    Rel(chat, mail, "Sends reset links", "SMTP")
    Rel(xmpp, chat, "Connects / federates", "XMPP (future)")

    UpdateLayoutConfig($c4ShapeInRow="2", $c4BoundaryInRow="1")
```

**Key qualities (from spec §3):**
- 300 concurrent users.
- Rooms of up to 1,000 participants.
- Message delivery < 3 s and presence updates < 2 s.
- 10,000+ message histories stay usable.
- Files are stored on local disk: up to 3 MB for images and 20 MB for other files.
