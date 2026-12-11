# ADR-0036: A room invitation ends when its inviter leaves the room

- **Status:** Accepted, 2026-12-12. Adds a rule next to the invitation bullets of [ADR-0029](0029-implementation-clarifications.md) §3; supersedes nothing.

## Context
Spec §2.4.9 says only "Users may invite other users to private rooms". ADR-0029 §3 settled the rest:

- any member of a private room may invite;
- the owner and admins may see the room's pending invitations;
- only the inviter, or the invitee, may withdraw one.

It did not say what happens to an invitation when its inviter stops being a member. Until now nothing happened. A whole-repository review found the consequence: a disruptive member could invite several accounts and then be removed and banned. The owner and admins still saw those invitations in the Invitations tab (INV-69), but could not withdraw them, because they had not sent them. Every invitee could still join, and the owner could only ban each one after they arrived. A member who left had the same effect.

Deleting an account already withdraws every invitation that account sent (`UserDeletedHandler`, ADR-0030 for the sweep that catches stragglers). Leaving the room and being removed from it did not.

## Decision
- **An invitation stands only while its inviter is a member of the room.** When a member leaves, or is removed (removal is a ban, INV-65), their pending invitations to that room are deleted in the same transaction, under the room lock. `InviteAsync` takes the same lock, so no invitation from them can be added meanwhile.
- **The invitees are told.** Each one, and the owner and admins, get `InvitationsChanged { roomId }`, as for any other invitation change (ADR-0022). Plain members are not told.
- **Invitations from other members are untouched**, including those the removed member received: those already went with the ban, as before.
- **Withdrawing by hand stays as ADR-0029 §3 says:** the inviter or the invitee. The owner and admins do not gain a withdraw right. With this rule the case that needed one, an inviter who is gone, no longer leaves anything behind.
- **Existing data:** a one-off Rooms migration (`WithdrawInvitationsOfFormerMembers`) deletes invitations whose inviter is no longer a member or is banned from the room, so stored data obeys the rule from the start.

## Consequences
- \+ Removing someone from a private room also cuts off everyone they had invited and not yet admitted, which is what an owner expects when removing a disruptive member.
- \+ Leaving, removal and account deletion now treat an inviter's invitations the same way.
- \- An invitation from a member who leaves on good terms disappears too. The invitee has to be invited again by someone still in the room. *Revisit* if users report this; letting the owner and admins re-issue or withdraw any invitation would be a separate decision.
