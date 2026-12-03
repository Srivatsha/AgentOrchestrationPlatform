// File: CanCallList.tsx
// Added 2026-12-03 (build-agents-as-tools 17.1b-2). The read-only "Can call" list of an agent step's inspector: the agents the pinned agent version may call
// (name and a version chip each), read from `GET agents/versions/{id}/delegates` through the narrow IAgentCatalogClient. It shows nothing when the version calls no
// one, while it loads, or when the read fails (a person without agents.view or a missing version sees no list, never an error here). It does not warn about
// connections or links: the agents are edited in Agent Hub, this list only says what the step's agent can reach.

import { useEffect, useState } from 'react';
import type { AgentDelegate, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';

/** Props of {@link CanCallList}. */
export interface CanCallListProps {
  /** The narrow catalog client (never fetch). */
  readonly agentCatalog: IAgentCatalogClient;
  /** The pinned agent version whose delegates are listed. */
  readonly versionId: string;
}

/**
 * The Can call list.
 * @param props See {@link CanCallListProps}.
 * @returns A short list (name and version chip per agent), or nothing when there is none to show.
 * @remarks Steps: 1. Read the version's delegates whenever the pinned version changes; ignore a late answer for an old version. 2. A failure or an empty answer renders nothing. 3. One row per agent: the name and a `v<number>` chip.
 */
export function CanCallList({ agentCatalog, versionId }: CanCallListProps) {
  const [delegates, setDelegates] = useState<readonly AgentDelegate[]>([]);
  useEffect(() => {
    let cancelled = false;
    setDelegates([]);
    agentCatalog
      .getVersionDelegates(versionId)
      .then((list) => {
        if (!cancelled) setDelegates(list);
      })
      .catch(() => {
        if (!cancelled) setDelegates([]);
      });
    return () => {
      cancelled = true;
    };
  }, [agentCatalog, versionId]);
  if (delegates.length === 0) return null;
  return (
    <div className="flex flex-col gap-1" data-testid="can-call-list">
      <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Can call</h3>
      <ul className="flex flex-col gap-1" aria-label="Agents this agent can call">
        {delegates.map((d) => (
          <li key={d.agentVersionId} className="flex items-center gap-2 text-sm">
            <span>{d.agentName}</span>
            <span className="rounded-sm bg-surface-2 px-1.5 py-0.5 text-xs tabular-nums text-ink-muted">{`v${d.versionNumber}`}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}
