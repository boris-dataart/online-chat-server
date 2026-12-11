import type { ReactNode, Ref } from 'react';
import { InfoDrawerToggle } from './InfoDrawer';
import styles from './shell.module.css';

interface PageHeaderProps {
  title: string;
  description?: string;
  /** Shown beside the title (for example the other person's presence in a personal chat). */
  titleAddon?: ReactNode;
}

/** Centre-column heading: "# room-name" and its description in the chat view, page titles elsewhere. */
export function PageHeader({ title, description, titleAddon }: PageHeaderProps) {
  return (
    <header className={styles.pageHeader}>
      <div className={styles.pageTitleRow}>
        <h1 id="page-title" className={`${styles.pageTitle} truncate`} title={title}>
          {title}
        </h1>
        {titleAddon}
        <InfoDrawerToggle />
      </div>
      {description ? (
        <p className={`${styles.pageDescription} prose-wrap`} title={description}>
          {description}
        </p>
      ) : null}
    </header>
  );
}

interface MainPaneProps {
  title: string;
  description?: string;
  titleAddon?: ReactNode;
  /** Between the header and the scroll area: a state message that must not scroll away with the content. */
  banner?: ReactNode;
  /** The scrolling element, for views that manage their own scrolling (the message list). */
  scrollRef?: Ref<HTMLDivElement>;
  children: ReactNode;
  /** Docked under the scrolling area (the composer in chat views). */
  footer?: ReactNode;
}

/** The centre column: header, a scroll area that owns its scrolling, and an optional footer. */
export function MainPane({ title, description, titleAddon, banner, scrollRef, children, footer }: MainPaneProps) {
  return (
    <section className={styles.main} aria-labelledby="page-title">
      <PageHeader title={title} {...(description ? { description } : {})} {...(titleAddon ? { titleAddon } : {})} />
      {banner}
      <div ref={scrollRef} className={styles.scroll}>
        {children}
      </div>
      {footer}
    </section>
  );
}
