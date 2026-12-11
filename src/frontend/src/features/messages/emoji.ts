/**
 * The emoji the composer's picker offers (spec §4.3: "emoji in messages"). A short, familiar set: any other
 * emoji still works by typing or pasting it, because message text is plain UTF-8 (INV-10).
 * Kept as data, with no emoji library, so the picker adds nothing to the bundle but this list.
 */
export const EmojiSet: readonly string[] = [
  '😀', '😃', '😄', '😁', '😆', '😅', '😂', '🤣',
  '🙂', '🙃', '😉', '😊', '😇', '🥰', '😍', '🤩',
  '😘', '😋', '😛', '😜', '🤪', '😎', '🤓', '🥳',
  '😏', '😒', '😞', '😔', '😟', '😕', '🙁', '😣',
  '😖', '😫', '😩', '🥺', '😢', '😭', '😤', '😠',
  '😡', '🤯', '😳', '🥵', '🥶', '😱', '😨', '😰',
  '😥', '😓', '🤗', '🤔', '🤭', '🤫', '😐', '😑',
  '😶', '🙄', '😬', '😴', '🤤', '😷', '🤒', '🤕',
  '🤢', '🤮', '🥴', '😵', '👍', '👎', '👌', '✌️',
  '🤞', '🤝', '👏', '🙌', '🙏', '💪', '👀', '👋',
  '🤷', '🤦', '❤️', '🧡', '💛', '💚', '💙', '💜',
  '🖤', '💔', '✨', '🔥', '🎉', '🎂', '⭐', '✅',
  '❌', '⚠️', '💡', '📎', '📌', '🚀', '☕', '🍕',
];

/** How many emoji fit on one row of the picker's grid (arrow keys move by this much). */
export const EmojiColumns = 8;
