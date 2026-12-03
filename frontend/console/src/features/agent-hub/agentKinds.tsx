/**
 * File: agentKinds.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). The agent kinds in the Agent Hub, all from the server's `GET /api/v1/agents/kinds`: nothing here lists a
 * kind. `useAgentKinds` reads them once; `KindChip` draws the small chip with the server's short label (never the kind code); `availableKinds` picks the ones
 * an agent may be built as today. A kind the list does not know draws no chip, so a code never reaches the screen.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentKind } from '@/shared/api/IAgentCatalogClient';
import { TONE_CLASSES } from '@/shared/ui/StatusBadgeRegistry';

/**
 * Reads the agent kinds once.
 * @returns The kinds in the server's order, and whether the read has finished. A failed read gives an empty list (no chips, no kind choice, no filter).
 * @remarks Steps: 1. Call the client once per client instance. 2. Sort by the server's sort order. 3. On failure keep the empty list; kinds are only decoration here.
 */
export function useAgentKinds(): { kinds: AgentKind[]; loaded: boolean } {
  const { agentAuthoringClient } = useClients();
  const [state, setState] = useState<{ kinds: AgentKind[]; loaded: boolean }>({ kinds: [], loaded: false });
  useEffect(() => {
    let cancelled = false;
    agentAuthoringClient
      .listAgentKinds()
      .then((kinds) => {
        if (!cancelled) setState({ kinds: [...kinds].sort((a, b) => a.sortOrder - b.sortOrder), loaded: true });
      })
      .catch(() => {
        if (!cancelled) setState({ kinds: [], loaded: true });
      });
    return () => {
      cancelled = true;
    };
  }, [agentAuthoringClient]);
  return state;
}

/**
 * The kinds an agent may be built as now.
 * @param kinds All kinds from the server.
 * @returns Only the ones flagged available.
 */
export function availableKinds(kinds: readonly AgentKind[]): AgentKind[] {
  return kinds.filter((k) => k.isAvailable);
}

/**
 * Finds a kind by its code.
 * @param kinds All kinds from the server.
 * @param code The kind code of an agent or version, or null.
 * @returns The kind, or undefined when the code is empty or unknown.
 */
export function findKind(kinds: readonly AgentKind[], code: string | null | undefined): AgentKind | undefined {
  return code ? kinds.find((k) => k.code.toLowerCase() === code.toLowerCase()) : undefined;
}

/**
 * The small kind chip.
 * @param props The kinds from the server and the kind code to draw.
 * @returns A chip with the kind's short label, or nothing when the kind is unknown.
 */
export function KindChip({ kinds, code }: { kinds: readonly AgentKind[]; code: string | null | undefined }) {
  const kind = findKind(kinds, code);
  if (!kind) return null;
  return (
    <span data-testid="kind-chip" className={`inline-flex items-center rounded-sm px-1.5 py-0.5 text-xs font-medium ${TONE_CLASSES.neutral}`}>
      {kind.shortLabel}
    </span>
  );
}
