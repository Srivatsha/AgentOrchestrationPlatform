/**
 * File: ClientProvider.tsx
 * Supplies `IWorkflowRunReadClient`/`IApprovalClient` instances to the component tree via React
 * context (DIP -- components never import `fetch`/`axios`/`HttpWorkflowRunReadClient` directly).
 * Defaults to the real HTTP-backed implementations; component tests override `clients` with a
 * hand-written fake implementing the same interfaces (LSP -- any implementation is swappable
 * behind this context without a consuming hook's behavior changing), never by mocking the
 * network layer.
 */
import { createContext, useContext, useMemo, type ReactNode } from 'react';
import { HttpApprovalClient } from '../api/HttpApprovalClient';
import { HttpWorkflowRunReadClient } from '../api/HttpWorkflowRunReadClient';
import type { IApprovalClient } from '../api/IApprovalClient';
import type { IWorkflowRunReadClient } from '../api/IWorkflowRunReadClient';

/** The two client interfaces every data-fetching hook in this app depends on. */
export interface Clients {
  workflowRunReadClient: IWorkflowRunReadClient;
  approvalClient: IApprovalClient;
}

const ClientContext = createContext<Clients | null>(null);

/** Builds the default, real-HTTP-backed client set. */
function defaultClients(): Clients {
  return {
    workflowRunReadClient: new HttpWorkflowRunReadClient(),
    approvalClient: new HttpApprovalClient(),
  };
}

/**
 * Provides client instances to the tree.
 * @param clients Overrides the default real clients -- tests pass hand-written fakes here.
 * @param children The subtree that will consume `useClients`.
 */
export function ClientProvider({ clients, children }: { clients?: Clients; children: ReactNode }) {
  const value = useMemo(() => clients ?? defaultClients(), [clients]);
  return <ClientContext.Provider value={value}>{children}</ClientContext.Provider>;
}

/** Reads the current client set. Must be called under `ClientProvider`. */
export function useClients(): Clients {
  const ctx = useContext(ClientContext);
  if (!ctx) {
    throw new Error('useClients must be used within a ClientProvider.');
  }
  return ctx;
}
