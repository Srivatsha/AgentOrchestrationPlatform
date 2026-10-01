/**
 * File: TenantContext.tsx
 * The one tenant-resolution mechanism in this app: the tenant id is read from `AuthContext`'s
 * session (itself decoded once, at sign-in, from the token's `tenant_id` claim) and exposed here
 * unchanged. No component re-derives a tenant id any other way -- there is deliberately no second
 * decode, no URL param, no local-storage fallback. The server remains the actual authority: every
 * gateway endpoint re-resolves the tenant itself from the validated claim on each request (see
 * `RunsController.ResolveTenantId`); this context exists only so the UI can display/scope by
 * tenant without a network round trip per component.
 */
import { createContext, useContext, useMemo, type ReactNode } from 'react';
import { useAuth } from './AuthContext';

const TenantContext = createContext<string | null>(null);

/**
 * Supplies the current tenant id to the tree, sourced from `AuthContext` alone.
 * @param children The subtree that needs tenant context (in practice, everything under
 * `AuthProvider` once signed in).
 */
export function TenantProvider({ children }: { children: ReactNode }) {
  const { session } = useAuth();
  const tenantId = useMemo(() => session?.tenantId ?? null, [session]);
  return <TenantContext.Provider value={tenantId}>{children}</TenantContext.Provider>;
}

/** Reads the current tenant id, or `null` if no one is signed in yet. */
export function useTenantId(): string | null {
  return useContext(TenantContext);
}
