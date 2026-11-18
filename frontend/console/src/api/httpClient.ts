/**
 * File: httpClient.ts
 * The single `fetch` wrapper used by every real client implementation in this directory.
 * Components never import this file directly (DIP -- see component-technical-specification.md
 * §1's SOLID section); only `HttpWorkflowRunReadClient`/`HttpApprovalClient` do. Centralizing
 * this here means the bearer-token attachment, idempotency-key header, and error classification
 * are written once instead of once per client method.
 */
import { getToken } from '../auth/tokenStore';
import { ApiError } from './errors';

/** Options accepted by `apiFetch`, layered on top of the subset of `RequestInit` it needs. */
export interface ApiFetchOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
  body?: unknown;
  /** Sent as the `Idempotency-Key` header -- required by the gateway on `POST /api/v1/runs`
   * and `POST /api/v1/approvals/{taskId}/resolve`. */
  idempotencyKey?: string;
  signal?: AbortSignal;
  /** Extra request headers, such as the `If-Match` row-version token a catalog publish needs. Never used for credentials. */
  headers?: Record<string, string>;
}

/**
 * Issues an authenticated JSON request against the gateway (proxied through Vite's dev server --
 * see `vite.config.ts`'s own header) and returns the parsed body, or throws `ApiError`.
 * @param path The gateway-relative path, e.g. `/api/v1/runs/{runId}`.
 * @param options Method/body/idempotency-key, all optional (defaults to a GET).
 * @returns The parsed JSON body, typed `T` by the caller.
 * @remarks
 * Steps:
 * 1. Attach `Authorization: Bearer <token>` from the in-memory token store, if one is set.
 * 2. Attach `Idempotency-Key` when the caller supplies one.
 * 3. Serialize `body` as JSON when present.
 * 4. On a network-level failure (fetch itself throwing -- offline, DNS, CORS), wrap it in an
 *    `ApiError` of kind `"network"` rather than letting a raw `TypeError` escape.
 * 5. On a non-2xx response, build an `ApiError` via `ApiError.fromResponse` and throw it.
 * 6. On success with no body (204), return `undefined` as `T`; otherwise parse and return JSON.
 */
export async function apiFetch<T>(path: string, options: ApiFetchOptions = {}): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  const token = getToken();
  if (token) {
    headers.Authorization = `Bearer ${token}`;
  }
  if (options.idempotencyKey) {
    headers['Idempotency-Key'] = options.idempotencyKey;
  }
  if (options.headers) {
    Object.assign(headers, options.headers);
  }

  let init: RequestInit = { method: options.method ?? 'GET', headers, signal: options.signal };
  if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init = { ...init, body: JSON.stringify(options.body) };
  }

  let response: Response;
  try {
    response = await fetch(path, init);
  } catch {
    throw new ApiError('Could not reach the server. Check your connection and try again.', null, 'network');
  }

  if (!response.ok) {
    throw await ApiError.fromResponse(response);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

/** The page envelope the Gateway's paged lists return: `{ items, totalCount, page, pageSize }`. */
export interface PageEnvelope<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/** The largest page the Gateway serves; the client asks for it when it wants a whole list. */
export const MAX_PAGE_SIZE = 100;

/**
 * Reads a whole server-paged list by following its pages (build-console-pagination).
 * @param path The route, with or without a query string; `page` and `pageSize` are added here.
 * @returns Every row, in server order. A route that still answers a bare array is returned as is.
 * @remarks
 * Steps:
 * 1. Request page 1 at the largest page size.
 * 2. If the body is an array (an unpaged route), return it.
 * 3. Otherwise keep requesting the next page until the rows collected reach `totalCount` or a page comes back empty.
 */
export async function fetchAllPages<T>(path: string): Promise<T[]> {
  const sep = path.includes('?') ? '&' : '?';
  const rows: T[] = [];
  for (let page = 1; ; page++) {
    const body = await apiFetch<PageEnvelope<T> | T[]>(`${path}${sep}page=${page}&pageSize=${MAX_PAGE_SIZE}`);
    if (Array.isArray(body)) return body;
    rows.push(...body.items);
    if (body.items.length === 0 || rows.length >= body.totalCount) return rows;
  }
}
