/**
 * File: useCatalogFilters.ts
 * Added 2026-11-15 (build-connector-operations-catalog). Where a catalog table keeps its filters (category, status,
 * search). In the Agent Hub they live in the URL search parameters, so a filtered view can be linked to and survives a
 * reload; the other parameters (tab, connector, project) are left alone and a change replaces the history entry so Back
 * does not step through every keystroke. In a modal (Workflow Studio's node reference) writing the URL would disturb
 * the page behind, so the same hook keeps the values in component state instead.
 */
import { useCallback, useState } from 'react';
import { useSearchParams } from 'react-router-dom';

/** The filter values by name; a missing name reads as the empty string. */
export type FilterValues = Readonly<Record<string, string>>;

/**
 * Reads and writes the filters.
 * @param names The filter names to manage (URL parameter names when `inUrl`).
 * @param inUrl True to hold them in the URL, false to hold them in state.
 * @returns The current values, a setter for one name (an empty value removes it), and a clearer for all of them.
 * @remarks
 * Steps:
 * 1. Both stores are always created (hooks cannot be conditional); only the chosen one is read.
 * 2. Setting a value updates that one name and keeps the rest.
 * 3. Clearing removes every managed name.
 */
export function useCatalogFilters(names: readonly string[], inUrl: boolean): { values: FilterValues; set(name: string, value: string): void; clear(): void } {
  const [params, setParams] = useSearchParams();
  const [local, setLocal] = useState<FilterValues>({});
  const key = names.join('|');

  const values: FilterValues = inUrl ? Object.fromEntries(names.map((n) => [n, params.get(n) ?? ''])) : local;

  const set = useCallback(
    (name: string, value: string) => {
      if (inUrl) {
        setParams(
          (prev) => {
            const next = new URLSearchParams(prev);
            if (value) next.set(name, value);
            else next.delete(name);
            return next;
          },
          { replace: true },
        );
      } else {
        setLocal((prev) => ({ ...prev, [name]: value }));
      }
    },
    [inUrl, setParams],
  );

  const clear = useCallback(() => {
    if (inUrl) {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev);
          for (const n of key.split('|')) next.delete(n);
          return next;
        },
        { replace: true },
      );
    } else {
      setLocal({});
    }
  }, [inUrl, setParams, key]);

  return { values, set, clear };
}
