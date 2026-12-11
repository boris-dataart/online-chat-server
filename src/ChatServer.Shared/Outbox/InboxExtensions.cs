using Microsoft.EntityFrameworkCore;

namespace ChatServer.Shared.Outbox;

public static class InboxExtensions
{
    /// <summary>
    /// Records that <paramref name="handler"/> is applying <paramref name="eventId"/>. Call it <b>inside the handler's own
    /// transaction</b>, before the handler's changes: a crash rolls the marker back with them, and a replay after a
    /// commit finds it and returns <c>false</c>, so the handler must then do nothing (INV-97).
    /// </summary>
    public static async Task<bool> TryBeginAsync(
        this DbContext db, Guid eventId, string handler, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The inbox marker must be written inside the handler's transaction.");
        }

        var entity = db.Model.FindEntityType(typeof(InboxMessage))
            ?? throw new InvalidOperationException("This module's DbContext does not map the inbox (modelBuilder.AddInbox()).");
        var table = $"\"{entity.GetSchema()}\".\"{entity.GetTableName()}\"";

#pragma warning disable EF1002, EF1003 // Schema and table come from the EF model, never from input; values are parameters.
        var inserted = await db.Database.ExecuteSqlRawAsync(
            $"INSERT INTO {table} (event_id, handler, processed_at) VALUES ({{0}}, {{1}}, {{2}}) ON CONFLICT DO NOTHING",
            [eventId, handler, clock.GetUtcNow()],
            cancellationToken);
#pragma warning restore EF1002, EF1003
        return inserted == 1;
    }
}
