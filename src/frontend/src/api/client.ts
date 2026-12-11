import { createContext, useContext } from 'react';
import { createAttachmentsApi, type AttachmentsApi } from './attachments';
import { createHttpClient, type FetchLike, type HttpClient } from './http';
import { createIdentityApi, type IdentityApi } from './identity';
import { createMessagingApi, type MessagingApi } from './messaging';
import { createPresenceApi, type PresenceApi } from './presence';
import { createRoomsApi, type RoomsApi } from './rooms';
import { createSocialApi, type SocialApi } from './social';

/** Everything the UI needs from the server. Tests pass a fake through ApiContext. */
export interface ApiClient {
  identity: IdentityApi;
  rooms: RoomsApi;
  social: SocialApi;
  messaging: MessagingApi;
  attachments: AttachmentsApi;
  presence: PresenceApi;
  onUnauthorized: HttpClient['onUnauthorized'];
}

export function createApiClient(fetchImpl: FetchLike): ApiClient {
  const http = createHttpClient(fetchImpl);
  return {
    identity: createIdentityApi(http),
    rooms: createRoomsApi(http),
    social: createSocialApi(http),
    messaging: createMessagingApi(http),
    attachments: createAttachmentsApi(http),
    presence: createPresenceApi(http),
    onUnauthorized: http.onUnauthorized,
  };
}

export const ApiContext = createContext<ApiClient | null>(null);

export function useApi(): ApiClient {
  const api = useContext(ApiContext);
  if (!api) throw new Error('useApi must be used inside <ApiContext.Provider>.');
  return api;
}
