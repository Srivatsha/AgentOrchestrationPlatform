/**
 * File: useHubLoad.ts
 * Added 2026-11-13 (build-library-console). One small hook for the Agent Hub's reads: runs an async loader,
 * exposes loading, ready or error (always an `ApiError`, so a 403 is `kind: 'forbidden'`), and a `reload`
 * function. A stale answer (the inputs changed, or the component unmounted) is ignored. Kept here, not copied
 * into each tab, so every tab shows the same four states the same way.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '@/shared/api/errors';

/** A read that is in flight, finished, or failed. */
export type HubLoad<T> =
  | { readonly status: 'loading' }
  | { readonly status: 'ready'; readonly data: T }
  | { readonly status: 'error'; readonly error: ApiError };

/**
 * Runs `loader` now and whenever `deps` change or `reload` is called.
 * @param loader Produces the data; read through a ref, so it may close over props without being a dependency.
 * @param deps The values that should trigger a fresh load (a client, a filter).
 * @returns The current load state and a `reload` function.
 * @remarks
 * Steps:
 * 1. On each trigger, set `loading` and call the loader.
 * 2. Ignore the answer when a newer trigger or an unmount happened meanwhile.
 * 3. Wrap any non-ApiError rejection in an unknown `ApiError` so callers branch on one type.
 */
export function useHubLoad<T>(loader: () => Promise<T>, deps: readonly unknown[]): { state: HubLoad<T>; reload: () => void } {
  const [state, setState] = useState<HubLoad<T>>({ status: 'loading' });
  const [token, setToken] = useState(0);
  const loaderRef = useRef(loader);
  loaderRef.current = loader;

  useEffect(() => {
    let cancelled = false;
    setState({ status: 'loading' });
    loaderRef
      .current()
      .then((data) => {
        if (!cancelled) setState({ status: 'ready', data });
      })
      .catch((err: unknown) => {
        if (!cancelled) setState({ status: 'error', error: err instanceof ApiError ? err : new ApiError('Could not load this.', null, 'unknown') });
      });
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, token]);

  const reload = useCallback(() => setToken((n) => n + 1), []);
  return { state, reload };
}
