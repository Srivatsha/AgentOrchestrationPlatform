/**
 * File: ProjectContext.tsx
 * Added 2026-10-30 (flat project scoping). The one place a "currently selected project" is
 * tracked across the app -- the top-right project dropdown (AppShell) writes it, and whichever
 * page wants to scope itself by project (Workflow Studio's left pane) reads it. Deliberately NOT
 * server session state the way TenantContext.tsx's tenant id is: a selected project is a pure
 * client-side navigation convenience, so it is stored as plain React state and mirrored to
 * `localStorage` only as a per-viewer convenience (never read back by the server, never shared
 * between viewers) -- consistent with this app's own established browser-storage discipline (see
 * AppShell.tsx's sidebar-collapsed precedent). Approvals deliberately does NOT read this context
 * (see the design discussion that preceded this chunk): an approver's inbox stays cross-project by
 * default, so it is not wired to this selection.
 */
import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react';

const SELECTED_PROJECT_ID_KEY = 'console.selectedProjectId';

function readPersisted(): string | null {
  try {
    return localStorage.getItem(SELECTED_PROJECT_ID_KEY);
  } catch {
    return null;
  }
}

function writePersisted(projectId: string | null) {
  try {
    if (projectId) {
      localStorage.setItem(SELECTED_PROJECT_ID_KEY, projectId);
    } else {
      localStorage.removeItem(SELECTED_PROJECT_ID_KEY);
    }
  } catch {
    // Best-effort only -- a private/blocked-storage browser just loses the preference across reloads.
  }
}

interface SelectedProjectContextValue {
  selectedProjectId: string | null;
  setSelectedProjectId: (projectId: string | null) => void;
}

const SelectedProjectContext = createContext<SelectedProjectContextValue | null>(null);

/** Supplies the selected-project id and its setter to the tree. */
export function SelectedProjectProvider({ children }: { children: ReactNode }) {
  const [selectedProjectId, setSelectedProjectIdState] = useState<string | null>(readPersisted);

  const setSelectedProjectId = useCallback((projectId: string | null) => {
    setSelectedProjectIdState(projectId);
    writePersisted(projectId);
  }, []);

  const value = useMemo(() => ({ selectedProjectId, setSelectedProjectId }), [selectedProjectId, setSelectedProjectId]);

  return <SelectedProjectContext.Provider value={value}>{children}</SelectedProjectContext.Provider>;
}

/** Reads the current selected-project id and its setter. Must be called under `SelectedProjectProvider`. */
export function useSelectedProject(): SelectedProjectContextValue {
  const ctx = useContext(SelectedProjectContext);
  if (!ctx) {
    throw new Error('useSelectedProject must be used within a SelectedProjectProvider.');
  }
  return ctx;
}
