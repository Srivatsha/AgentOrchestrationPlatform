/**
 * File: useProjectScope.ts
 * The one place a "current project" is read and written. The scope is held in the URL as the
 * `projectId` query parameter, the same parameter the Runs list and Environments pages already use,
 * so a link, a reload or Back restores exactly the same scope. An absent parameter is the explicit
 * "All projects" choice; nothing is ever selected silently, and there is no second store (the old
 * React-state and `localStorage` selection was removed in build-project-scoping).
 */
import { useCallback } from 'react';
import { useSearchParams } from 'react-router-dom';

/** The URL query parameter that carries the project scope. */
export const PROJECT_SCOPE_PARAM = 'projectId';

/** The current project scope and its setter. */
export interface ProjectScope {
  /** The project in the URL, or null for "All projects". */
  projectId: string | null;
  /** Sets the scope (null or empty = "All projects"), replacing the history entry and keeping other parameters. */
  setProjectId: (projectId: string | null) => void;
}

/**
 * Reads and writes the project scope held in the URL.
 * @returns The scope and a setter.
 * @remarks
 * Steps:
 * 1. Read `projectId` from the query string; empty or absent means "All projects" (null).
 * 2. The setter copies the current parameters, sets or deletes `projectId`, and replaces the history entry.
 */
export function useProjectScope(): ProjectScope {
  const [searchParams, setSearchParams] = useSearchParams();
  const projectId = searchParams.get(PROJECT_SCOPE_PARAM) || null;

  const setProjectId = useCallback(
    (next: string | null) => {
      setSearchParams(
        (prev) => {
          const params = new URLSearchParams(prev);
          if (next) params.set(PROJECT_SCOPE_PARAM, next);
          else params.delete(PROJECT_SCOPE_PARAM);
          return params;
        },
        { replace: true },
      );
    },
    [setSearchParams],
  );

  return { projectId, setProjectId };
}
