import type { ReactNode } from 'react';
import styles from './shell.module.css';

interface PageHeaderProps {
  title: string;
  description?: string;
}

/** Centre-column heading: "# room-name" and its description in the chat view, page titles elsewhere. */
export function PageHeader({ title, description }: PageHeaderProps) {
  return (
    <header className={styles.pageHeader}>
      <h1 id="page-title" className={`${styles.pageTitle} truncate`} title={title}>
        {title}
      </h1>
      {description ? <p className={`${styles.pageDescription} prose-wrap`}>{description}</p> : null}
    </header>
  );
}

interface MainPaneProps {
  title: string;
  description?: string;
  children: ReactNode;
  /** Docked under the scrolling area (the composer in chat views). */
  footer?: ReactNode;
}

/** The centre column: header, a scroll area that owns its scrolling, and an optional footer. */
export function MainPane({ title, description, children, footer }: MainPaneProps) {
  return (
    <section className={styles.main} aria-labelledby="page-title">
      <PageHeader title={title} {...(description ? { description } : {})} />
      <div className={styles.scroll}>{children}</div>
      {footer}
    </section>
  );
}
