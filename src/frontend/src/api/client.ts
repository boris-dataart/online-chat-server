import { createContext, useContext } from 'react';
import { createHttpClient, type FetchLike, type HttpClient } from './http';
import { createIdentityApi, type IdentityApi } from './identity';

/** Everything the UI needs from the server. Tests pass a fake through ApiContext. */
export interface ApiClient {
  identity: IdentityApi;
  onUnauthorized: HttpClient['onUnauthorized'];
}

export function createApiClient(fetchImpl: FetchLike): ApiClient {
  const http = createHttpClient(fetchImpl);
  return { identity: createIdentityApi(http), onUnauthorized: http.onUnauthorized };
}

export const ApiContext = createContext<ApiClient | null>(null);

export function useApi(): ApiClient {
  const api = useContext(ApiContext);
  if (!api) throw new Error('useApi must be used inside <ApiContext.Provider>.');
  return api;
}
