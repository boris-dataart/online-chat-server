using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Rooms.Domain;

/// <summary>Validated room name. Uniqueness is case-insensitive via <see cref="Normalized"/> (INV-60).</summary>
internal sealed record RoomName
{
    private RoomName(string display) => Display = display;

    public string Display { get; }

    public string Normalized => Room.Normalize(Display);

    public static Result<RoomName> Create(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Result.Fail<RoomName>(new ValidationError("rooms.name_required", "Room name is required."));
        }

        if (trimmed.Length > Limits.MaxRoomNameLength)
        {
            return Result.Fail<RoomName>(new ValidationError(
                "rooms.name_too_long", $"Room name must be at most {Limits.MaxRoomNameLength} characters."));
        }

        // Control and zero-width characters make visually identical, "unique" names possible.
        if (trimmed.Any(c => char.IsControl(c) || c is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2060' or '\uFEFF'))
        {
            return Result.Fail<RoomName>(new ValidationError("rooms.name_invalid", "Room name contains invalid characters."));
        }

        return Result.Ok(new RoomName(trimmed));
    }
}
