import type { ElementType } from 'react';

interface TruncateProps {
  text: string;
  as?: ElementType;
  className?: string;
  /** Tooltip; defaults to the full text. */
  title?: string;
}

/**
 * Single-line text that ends in an ellipsis when it does not fit. The full text stays available
 * in the tooltip. The parent must allow shrinking (min-width: 0 on flex and grid children).
 */
export function Truncate({ text, as: Tag = 'span', className, title = text }: TruncateProps) {
  return (
    <Tag className={`truncate${className ? ` ${className}` : ''}`} title={title}>
      {text}
    </Tag>
  );
}
