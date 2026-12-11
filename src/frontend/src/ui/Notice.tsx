import type { ReactNode } from 'react';
import styles from './ui.module.css';

interface NoticeProps {
  tone?: 'info' | 'success' | 'error';
  children: ReactNode;
}

/** Inline status message. Errors use role="alert" so screen readers announce them. */
export function Notice({ tone = 'info', children }: NoticeProps) {
  return (
    <div className={`${styles.notice} ${styles[`notice-${tone}`]}`} role={tone === 'error' ? 'alert' : 'status'}>
      {children}
    </div>
  );
}
