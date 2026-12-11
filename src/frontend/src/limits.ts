/**
 * Mirrors src/ChatServer.Shared/Primitives/Limits.cs (spec §2.5.2, §3.4, ADR-0029 §1).
 * The server is authoritative; these only drive client-side hints and validation.
 * Keep in step with Limits.cs: tests/ChatServer.UnitTests/FrontendLimitsTests.cs fails on drift.
 *
 * Character limits count UTF-16 code units (JS `string.length`), the same unit as .NET `string.Length`.
 */
export const Limits = {
  MinUsernameLength: 3,
  MaxUsernameLength: 32,
  MaxEmailLength: 320,
  MinPasswordLength: 8,
  MaxPasswordLength: 128,
  MaxRoomNameLength: 64,
  MaxRoomDescriptionLength: 1024,
  MaxRoomParticipants: 1000,
  MaxFileNameLength: 255,
  MaxAttachmentCommentLength: 1024,
  MaxFriendRequestTextLength: 500,
  MaxAttachmentsPerMessage: 10,
  MaxMessageTextBytes: 3072,
  MaxImageBytes: 3145728,
  MaxFileBytes: 20971520,
  MaxUnreadCount: 100,
  DefaultHistoryPageSize: 50,
} as const;
