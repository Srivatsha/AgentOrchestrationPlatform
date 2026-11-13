// File: AgentToolCallCaps.tsx
// Read-only display of a pinned agent version's tool-call caps, shown under the agent pin in the
// Studio inspector. The caps are set on the agent version (and frozen when it is published); a
// tenant-wide maximum can only lower them. The tenant maximum is read through the injected
// IAgentCatalogClient and is for tenant administrators only: any failure (a 403 for everyone else)
// quietly falls back to a plain sentence, never an error. There are no inputs here by design.

import { useEffect, useState } from 'react';
import type { AgentCatalogVersion, AgentToolCallSettings, IAgentCatalogClient } from '../../../api/IAgentCatalogClient';

/** Props for the caps display. */
export interface AgentToolCallCapsProps {
  readonly version: AgentCatalogVersion;
  readonly agentCatalog: IAgentCatalogClient;
}

/** The tenant maximum: still loading, known, or not available to this user. */
type TenantMax = { readonly status: 'loading' } | { readonly status: 'known'; readonly value: AgentToolCallSettings } | { readonly status: 'unavailable' };

/**
 * Renders the version's two caps and what the tenant maximum does to them.
 *
 * Steps:
 * 1. Read the tenant maximum once per mount; any rejection (403 for non-admins, or an outage) means "unavailable".
 * 2. If the version has no caps (older data), say so instead of showing blanks.
 * 3. Otherwise list both caps. When the tenant maximum is known and lower, also show the effective value.
 */
export function AgentToolCallCaps({ version, agentCatalog }: AgentToolCallCapsProps) {
  const [tenantMax, setTenantMax] = useState<TenantMax>({ status: 'loading' });

  useEffect(() => {
    let cancelled = false;
    setTenantMax({ status: 'loading' });
    agentCatalog
      .getToolCallSettings()
      .then((value) => {
        if (!cancelled) setTenantMax({ status: 'known', value });
      })
      .catch(() => {
        if (!cancelled) setTenantMax({ status: 'unavailable' });
      });
    return () => {
      cancelled = true;
    };
  }, [agentCatalog]);

  const perResponse = version.maxToolCallsPerResponse;
  const perNode = version.maxToolCallsPerNode;

  if (perResponse === undefined || perNode === undefined) {
    return (
      <p className="text-xs text-ink-muted" data-testid="agent-caps-missing">
        This version does not report its tool-call limits. The platform defaults apply.
      </p>
    );
  }

  const max = tenantMax.status === 'known' ? tenantMax.value : null;
  const effectiveResponse = max ? Math.min(perResponse, max.maxToolCallsPerResponse) : perResponse;
  const effectiveNode = max ? Math.min(perNode, max.maxToolCallsPerNode) : perNode;

  return (
    <div className="flex flex-col gap-1 text-xs" data-testid="agent-caps" aria-label="Tool-call limits of the pinned version">
      <span className="text-ink-soft">Tool-call limits (set on this version, read-only)</span>
      <dl className="grid grid-cols-[1fr_auto] gap-x-2 gap-y-0.5 px-2 py-1 rounded-sm bg-surface text-ink border border-border">
        <dt>Tool calls per response</dt>
        <dd data-testid="agent-cap-response">{perResponse}</dd>
        <dt>Tool calls per run step</dt>
        <dd data-testid="agent-cap-node">{perNode}</dd>
        {max && effectiveResponse !== perResponse && (
          <>
            <dt>Allowed per response (tenant maximum {max.maxToolCallsPerResponse})</dt>
            <dd data-testid="agent-cap-response-effective">{effectiveResponse}</dd>
          </>
        )}
        {max && effectiveNode !== perNode && (
          <>
            <dt>Allowed per run step (tenant maximum {max.maxToolCallsPerNode})</dt>
            <dd data-testid="agent-cap-node-effective">{effectiveNode}</dd>
          </>
        )}
      </dl>
      <p className="text-ink-muted" data-testid="agent-caps-note">
        {tenantMax.status === 'loading'
          ? 'Checking the tenant maximum…'
          : max
            ? 'The lower of the version limit and the tenant maximum applies.'
            : 'Your tenant maximum can lower these. A tenant administrator can see it.'}
      </p>
    </div>
  );
}
