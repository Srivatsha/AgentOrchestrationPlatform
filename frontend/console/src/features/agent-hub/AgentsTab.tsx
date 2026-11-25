/**
 * File: AgentsTab.tsx
 * Updated 2026-11-25 (polish part 3): the purpose line and the New agent button moved into the page header band (state lifted to AgentHubPage).
 * Added 2026-11-13 (build-library-console). The Agent Hub's Agents tab: a dense table of the tenant's agents with
 * name, owning project, owner, latest version, status and a Where used button. New agent is offered only to
 * holders of `agents.manage`. Selecting a name opens the editor (the page holds the selection in the URL).
 * Loading, empty, error and 403 each have their own state. There is no sharing control here: sharing an agent
 * across projects is a later chunk (build-agent-sharing); the owning project is shown and nothing more.
 */
import { useState } from 'react';
import { Pager } from '@/shared/ui/Pager';
import { useClients } from '@/shared/api/ClientProvider';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';
import type { AgentSummary } from '@/shared/api/IAgentCatalogClient';
import { Button, EmptyState } from '@/shared/ui';
import { IconAgentHub } from '@/shared/ui/icons';
import { CreateItemDialog } from './CreateItemDialog';
import { HubLoadNotice, ProjectCell, StatusPill, hubStatusOf, latestVersionLabel } from './HubParts';
import { UsageDialog } from './UsagePanels';
import { useAgentHubAccess } from './useAgentHubAccess';

/**
 * The Agents tab.
 * @param props The project filter from the URL and the open-editor callback.
 * @returns The agents table with its states, the create dialog and the usage dialog.
 * @remarks
 * Steps:
 * 1. Load ONE server page of agents (for the project filter, when one is chosen); the page and page size come from the URL.
 * 2. Show loading, then a 403 note or an error with Retry, then an empty state, then the table.
 * 3. New agent creates through the client and opens the editor on the new id.
 * 4. Where used opens a dialog that reads the usage route on demand.
 */
export function AgentsTab({ projectId, onOpen, creating: creatingProp, onCreatingChange }: { projectId: string | null; onOpen(agentId: string): void; creating?: boolean; onCreatingChange?(v: boolean): void }) {
  const { agentAuthoringClient } = useClients();
  const { canCreateAgent } = useAgentHubAccess();
  const {
    items: agents,
    paging,
    isLoading,
    error,
    refresh: reload,
  } = usePagedQuery<AgentSummary>((page, pageSize) => agentAuthoringClient.listAgentSummariesPage(projectId, page, pageSize), [agentAuthoringClient, projectId], {
    resetKey: projectId ?? '',
    failureMessage: 'Could not load this.',
  });
  // The "New agent" button lives in the page header (AgentHubPage), which holds this flag; standalone use keeps it here.
  const [localCreating, setLocalCreating] = useState(false);
  const creating = creatingProp ?? localCreating;
  const setCreating = onCreatingChange ?? setLocalCreating;
  const [usageFor, setUsageFor] = useState<{ id: string; name: string } | null>(null);

  return (
    <section aria-label="Agents" className="flex flex-col gap-3">
      <HubLoadNotice loading={isLoading} error={error} noun="agents" onRetry={reload} />
      {!isLoading && !error && agents.length === 0 && (
        <EmptyState
          icon={<IconAgentHub size={28} />}
          title="No agents yet"
          description={canCreateAgent ? 'Create an agent, give it instructions and tools, then publish a version to use it in a workflow.' : 'No agents have been created yet.'}
        />
      )}
      {!error && agents.length > 0 && (
        <div className="table-card">
          <table className="data-table">
            <caption className="sr-only">Agents</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Project</th>
                <th scope="col">Owner</th>
                <th scope="col">Latest version</th>
                <th scope="col">Status</th>
                <th scope="col">Where used</th>
              </tr>
            </thead>
            <tbody>
              {agents.map((a) => (
                <tr key={a.agentId}>
                  <td>
                    <button type="button" className="text-left font-medium text-accent hover:underline focus-visible:underline" onClick={() => onOpen(a.agentId)}>
                      {a.name}
                    </button>
                    {a.description && <div className="max-w-md truncate text-xs text-ink-muted">{a.description}</div>}
                  </td>
                  <td>
                    <ProjectCell name={a.projectName} projectId={a.projectId} />
                  </td>
                  <td>{a.ownerDisplayName ?? <span className="text-ink-muted">Unknown</span>}</td>
                  <td className="tabular-nums">{latestVersionLabel(a)}</td>
                  <td>
                    <StatusPill status={hubStatusOf(a)} />
                  </td>
                  <td>
                    <Button size="sm" aria-label={`Where ${a.name} is used`} onClick={() => setUsageFor({ id: a.agentId, name: a.name })}>
                      Where used
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Agents pages" className="border-t border-line px-3" />
        </div>
      )}
      {creating && (
        <CreateItemDialog
          kind="agent"
          defaultProjectId={projectId}
          onClose={() => setCreating(false)}
          onCreate={async (v) => {
            const created = await agentAuthoringClient.createAgent({ projectId: v.projectId, name: v.name, description: v.description || null });
            setCreating(false);
            onOpen(created.agentId);
          }}
        />
      )}
      {usageFor && <UsageDialog kind="agent" id={usageFor.id} name={usageFor.name} onClose={() => setUsageFor(null)} />}
    </section>
  );
}
