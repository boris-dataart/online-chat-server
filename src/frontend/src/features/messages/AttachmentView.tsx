import { useState } from 'react';
import type { AttachmentDto } from '../../realtime/events';
import { formatBytes } from './format';
import styles from './messages.module.css';

interface AttachmentViewProps {
  attachment: AttachmentDto;
  url: string;
  /**
   * The download failed. Every failure is the same 404 (INV-52), including "you no longer have access", so the owner
   * re-checks access (INV-68) and the view stops showing the file.
   */
  onUnavailable(): void;
}

/** An image is shown inline; any other file is a download card (spec §2.6). */
export function AttachmentView({ attachment, url, onUnavailable }: AttachmentViewProps) {
  const [failed, setFailed] = useState(false);

  if (failed) {
    return <div className={styles.unavailable}>File unavailable: {attachment.fileName}</div>;
  }

  if (attachment.isImage) {
    return (
      <figure className={styles.attachment}>
        <a href={url} target="_blank" rel="noopener noreferrer" aria-label={`Open ${attachment.fileName}`}>
          <img
            className={styles.image}
            src={url}
            alt={attachment.fileName}
            loading="lazy"
            onError={() => {
              setFailed(true);
              onUnavailable();
            }}
          />
        </a>
        {attachment.comment ? <figcaption className={`${styles.comment} prose-wrap`}>{attachment.comment}</figcaption> : null}
      </figure>
    );
  }

  return (
    <div className={`${styles.attachment} ${styles.fileCard}`}>
      <a className={styles.fileName} href={url} download={attachment.fileName}>
        {attachment.fileName}
      </a>
      <span className={styles.fileMeta}>{formatBytes(attachment.sizeBytes)}</span>
      {attachment.comment ? <span className={`${styles.comment} prose-wrap`}>{attachment.comment}</span> : null}
    </div>
  );
}
