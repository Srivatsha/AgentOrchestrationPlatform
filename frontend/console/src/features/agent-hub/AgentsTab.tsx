/**
 * File: AgentsTab.tsx
 * Updated 2026-12-03 (build-agents-as-tools 17.1b-2): Kind and Calls columns, the kind filter and the kind choice on New agent.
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
import type { AgentKind, AgentSummary } from '@/shared/api/IAgentCatalogClient';
import { Button, EmptyState, Segmented } from '@/shared/ui';
import { IconAgentHub } from '@/shared/ui/icons';
import { availableKinds, KindChip, useAgentKinds } from './agentKinds';
import { CreateItemDialog } from './CreateItemDialog';
import { KindChoiceDialog } from './KindChoiceDialog';
import { HubLoadNotice, ProjectCell, StatusPill, hubStatusOf, latestVersionLabel } from './HubParts';
import { UsageDialog } from './UsagePanels';
import { useAgentHubAccess } from './useAgentHubAccess';

/** The filter value that shows every kind (not a kind code; kind codes come from the server). */
const ALL_KINDS = '';

/**
 * The "Calls" cell: how many agents the latest version may call.
 * @param count The delegate count from the list; absent or 0 means none.
 * @returns "1 agent", "2 agents", or a dash when none.
 */
export function callsLabel(count: number | undefined): string {
  if (!count || count < 1) return '—';
  return count === 1 ? '1 agent' : `${count} agents`;
}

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
 * 5. (17.1b-2) Read the kinds once. Each row shows a Kind chip (the server's short label) and a Calls cell ("2 agents" or a dash). A segmented "All kinds / <short label>" filter
 *    narrows the rows on screen; it is hidden unless two or more kinds are available. New agent asks for the kind on cards (the full label) only when two or more are available,
 *    else it skips straight to the name form; the chosen kind travels to the editor in the URL (`kind`), which saves it with the first draft.
 */
export function AgentsTab({ projectId, onOpen, creating: creatingProp, onCreatingChange }: { projectId: string | null; onOpen(agentId: string, kindCode?: string): void; creating?: boolean; onCreatingChange?(v: boolean): void }) {
  const { agentAuthoringClient } = useClients();
  const { kinds } = useAgentKinds();
  const choosable = availableKinds(kinds);
  /** The kind picked on the kind-choice step; null while still choosing (only used when more than one kind is available). */
  const [pickedKind, setPickedKind] = useState<AgentKind | null>(null);
  const [kindFilter, setKindFilter] = useState<string>(ALL_KINDS);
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
  const shown = kindFilter === ALL_KINDS ? agents : agents.filter((a) => (a.kind ?? '').toLowerCase() === kindFilter.toLowerCase());
  /** Closes the create flow and forgets the kind chosen in it. */
  const closeCreate = () => {
    setPickedKind(null);
    setCreating(false);
  };
  // With two or more available kinds "New agent" first asks which kind; with one (or none read) it goes straight to the name form.
  const askKind = creating && choosable.length > 1 && pickedKind === null;
  const chosenKindCode = pickedKind?.code ?? (choosable.length === 1 ? choosable[0].code : undefined);

  return (
    <section aria-label="Agents" className="flex flex-col gap-3">
      <HubLoadNotice loading={isLoading} error={error} noun="agents" onRetry={reload} />
      {choosable.length > 1 && !error && agents.length > 0 && (
        <Segmented
          label="Filter by kind"
          value={kindFilter}
          onChange={(v: string | number) => setKindFilter(String(v))}
          options={[{ value: ALL_KINDS, label: 'All kinds' }, ...choosable.map((k) => ({ value: k.code, label: k.shortLabel }))]}
        />
      )}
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
                <th scope="col">Kind</th>
                <th scope="col">Calls</th>
                <th scope="col">Project</th>
                <th scope="col">Owner</th>
                <th scope="col">Latest version</th>
                <th scope="col">Status</th>
                <th scope="col">Where used</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((a) => (
                <tr key={a.agentId}>
                  <td>
                    <button type="button" className="text-left font-medium text-accent hover:underline focus-visible:underline" onClick={() => onOpen(a.agentId)}>
                      {a.name}
                    </button>
                    {a.description && <div className="max-w-md truncate text-xs text-ink-muted">{a.description}</div>}
                  </td>
                  <td>
                    <KindChip kinds={kinds} code={a.kind} />
                  </td>
                  <td className="tabular-nums">{callsLabel(a.delegateCount)}</td>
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
      {askKind && <KindChoiceDialog kinds={choosable} onChoose={setPickedKind} onClose={closeCreate} />}
      {creating && !askKind && (
        <CreateItemDialog
          kind="agent"
          defaultProjectId={projectId}
          onClose={closeCreate}
          onCreate={async (v) => {
            const created = await agentAuthoringClient.createAgent({ projectId: v.projectId, name: v.name, description: v.description || null });
            closeCreate();
            onOpen(created.agentId, chosenKindCode);
          }}
        />
      )}
      {usageFor && <UsageDialog kind="agent" id={usageFor.id} name={usageFor.name} onClose={() => setUsageFor(null)} />}
    </section>
  );
}
