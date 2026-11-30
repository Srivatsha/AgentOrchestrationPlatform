/**
 * File: ApprovalCountsProvider.tsx
 * One shared read of "how many items are waiting for me" (`GET /api/v1/approvals/counts`), used by the Approvals tab badges and the
 * left-menu badge so they always show the same numbers. It is mounted once, in the app shell. It reads when the user holds
 * `approvals.resolve`, repeats every 30 seconds while the page is visible, reads again when the page becomes visible, and exposes `refresh`
 * so a page can read again right after the user decides something. A failed read keeps the last numbers (a badge is a hint, never an error).
 * Outside a provider (a page rendered alone in a test) the hook reports no counts and `refresh` does nothing, so no badge shows.
 */
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ApprovalCounts } from '@/shared/api/types';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { useTenantId } from '@/features/auth/TenantContext';

/** How often the counts are read while the page is visible. */
export const APPROVAL_COUNTS_POLL_MS = 30_000;

/** What {@link useApprovalCounts} returns. */
export interface ApprovalCountsState {
  /** The latest counts, or null before the first read, without permission, or outside a provider. */
  counts: ApprovalCounts | null;
  /** Reads the counts now (call it right after a decision). */
  refresh(): void;
}

const NONE: ApprovalCountsState = { counts: null, refresh: () => {} };
const Context = createContext<ApprovalCountsState>(NONE);

/**
 * Provides the shared approval counts to its subtree.
 * @param props `children`, and `pollMs` (tests may shorten the 30 s interval).
 * @returns The provider element.
 * @remarks
 * Steps:
 * 1. Do nothing unless the user holds `approvals.resolve` (the route would answer 403).
 * 2. Read once on mount (and when the tenant changes), then on a timer while the document is visible, and again when it becomes visible.
 * 3. Ignore a response that arrives after a newer read or after unmount; on failure keep the last counts.
 * 4. Expose a stable `refresh` that reads immediately.
 */
export function ApprovalCountsProvider({ children, pollMs = APPROVAL_COUNTS_POLL_MS }: { children: ReactNode; pollMs?: number }) {
  const { approvalClient } = useClients();
  const allowed = useHasPermission(PERMISSIONS.approvalsResolve);
  const tenantId = useTenantId();
  const [counts, setCounts] = useState<ApprovalCounts | null>(null);
  const latest = useRef(0);

  const refresh = useCallback(() => {
    if (!allowed) return;
    const mine = ++latest.current;
    approvalClient
      .getCounts()
      .then((c) => {
        if (mine === latest.current) setCounts(c);
      })
      .catch(() => {
        // A badge is a hint: keep what is shown rather than flashing an error.
      });
  }, [allowed, approvalClient]);

  useEffect(() => {
    setCounts(null);
    if (!allowed) return undefined;
    refresh();
    const timer = window.setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, pollMs);
    const onVisible = () => {
      if (document.visibilityState === 'visible') refresh();
    };
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      latest.current += 1;
      window.clearInterval(timer);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [allowed, refresh, pollMs, tenantId]);

  const value = useMemo<ApprovalCountsState>(() => ({ counts, refresh }), [counts, refresh]);
  return <Context.Provider value={value}>{children}</Context.Provider>;
}

/**
 * Reads the shared approval counts.
 * @returns The counts (or null) and `refresh`.
 */
export function useApprovalCounts(): ApprovalCountsState {
  return useContext(Context);
}
