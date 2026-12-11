import type { HttpClient } from './http';
import type { PresenceStatus } from '../realtime/events';

export interface PresenceEntry {
  userId: string;
  status: PresenceStatus;
}

export interface PresenceApi {
  /** Ids the caller may not observe are silently dropped by the server. At most 1000 per call. */
  snapshot(userIds: string[]): Promise<{ users: PresenceEntry[] }>;
}

export function createPresenceApi(http: HttpClient): PresenceApi {
  return {
    snapshot: (userIds) => http.request('/api/presence/snapshot', { method: 'POST', body: { userIds } }),
  };
}
