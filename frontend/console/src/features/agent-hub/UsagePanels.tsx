/**
 * File: UsagePanels.tsx
 * Added 2026-11-13 (build-library-console). "Where used" for an agent (the workflow versions that pin it) and for a
 * tool (the agent versions that pin it), as an inline panel and as a dialog the lists open. Both read the server's
 * usage routes through the injected clients. The server omits workflows in projects the caller cannot reach, so
 * a note says the list may be shorter than the truth (and a second line when the server reports `truncated`); a 404 (missing or not reachable) and a 403 each get a plain
 * message, never a crash.
 * Updated 2026-11-20 (build-console-polish): the agent panel can report how many distinct workflows it found (`onCount`), so the
 * agent page's Details card shows "Used by N workflows" from this one read instead of making a second request.
 */
import { useEffect } from 'react';
import { Link } from 'react-router-dom';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { Dialog } from '@/shared/ui/Dialog';
import { WorkflowNameWithProject } from '@/shared/ui/WorkflowNameWithProject';
import { EmptyState } from '@/shared/ui';
import { HubLoadNotice } from './HubParts';
import { useHubLoad } from './useHubLoad';

/**
 * Words a failed usage read.
 * @param error The failure.
 * @returns A sentence for 404 and 403, or null so the generic notice applies.
 */
function usageProblem(error: ApiError): string | null {
  if (error.kind === 'not-found') return 'Where-used is not available: this item was not found, or you cannot reach it.';
  if (error.kind === 'forbidden') return 'You do not have permission to see where this is used.';
  return null;
}

/**
 * Inline "where used" for an agent.
 * @param props The agent id, and an optional `onCount` callback told the number of distinct workflows (and whether the list was truncated) after a successful read.
 * @returns A table of workflow versions pinning the agent, or an empty, loading or error state.
 * @remarks Steps: load the usage; show 404/403 as a sentence; show rows with a link to open each workflow in Studio; note that unreachable projects are omitted.
 */
export function AgentUsagePanel({ agentId, onCount }: { agentId: string; onCount?: (count: number, truncated: boolean) => void }) {
  const { agentAuthoringClient } = useClients();
  const { state, reload } = useHubLoad(() => agentAuthoringClient.getAgentUsage(agentId), [agentAuthoringClient, agentId]);
  // Report the distinct workflow count once the read succeeds (a failed read reports nothing, so the caller omits the figure).
  useEffect(() => {
    if (state.status === 'ready' && onCount) onCount(new Set(state.data.map((u) => u.workflowId)).size, state.data.truncated === true);
  }, [state, onCount]);
  if (state.status === 'loading') return <HubLoadNotice loading error={null} noun="where this agent is used" />;
  if (state.status === 'error') {
    const text = usageProblem(state.error);
    return text ? (
      <p role="status" className="text-sm text-ink-soft">
        {text}
      </p>
    ) : (
      <HubLoadNotice loading={false} error={state.error} noun="where this agent is used" onRetry={reload} />
    );
  }
  if (state.data.length === 0) {
    return <EmptyState title="Not used yet" description="No workflow version pins this agent. Pin it from an agent step in Workflow Studio." />;
  }
  return (
    <div className="flex flex-col gap-2">
      <table className="data-table">
        <caption className="sr-only">Workflow versions that pin this agent</caption>
        <thead>
          <tr>
            <th scope="col">Workflow</th>
            <th scope="col">Workflow version</th>
            <th scope="col">Pins agent version</th>
          </tr>
        </thead>
        <tbody>
          {state.data.map((u) => (
            <tr key={`${u.workflowVersionId}/${u.agentVersionId}`}>
              <td>
                <WorkflowNameWithProject
                  name={
                    <Link className="text-accent hover:underline" to={`/workflow-studio?workflowId=${encodeURIComponent(u.workflowId)}`}>
                      {u.workflowName}
                    </Link>
                  }
                  projectName={u.projectName}
                />
              </td>
              <td>{`v${u.workflowVersionNumber} (${u.workflowVersionStatus})`}</td>
              <td>{`v${u.agentVersionNumber}`}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="text-xs text-ink-muted">Workflows in projects you cannot reach are not listed.</p>
      {state.data.truncated === true && (
        <p className="text-xs text-ink-muted" data-testid="usage-truncated">
          This list may be incomplete.
        </p>
      )}
    </div>
  );
}

/**
 * Inline "where used" for a tool.
 * @param props The tool id, and an optional `onCount` callback told the number of distinct agents pinning the tool after a successful read (the page's Details card shows it).
 * @returns A table of agent versions pinning the tool, or an empty, loading or error state.
 * @remarks Steps: load the usage; report the distinct agent count; show 404/403 as a sentence; show rows linking to the agent in the Agents tab.
 */
export function ToolUsagePanel({ toolId, onCount }: { toolId: string; onCount?: (count: number) => void }) {
  const { toolCatalogClient } = useClients();
  const { state, reload } = useHubLoad(() => toolCatalogClient.getToolUsage(toolId), [toolCatalogClient, toolId]);
  useEffect(() => {
    if (state.status === 'ready' && onCount) onCount(new Set(state.data.map((u) => u.agentId)).size);
  }, [state, onCount]);
  if (state.status === 'loading') return <HubLoadNotice loading error={null} noun="where this tool is used" />;
  if (state.status === 'error') {
    const text = usageProblem(state.error);
    return text ? (
      <p role="status" className="text-sm text-ink-soft">
        {text}
      </p>
    ) : (
      <HubLoadNotice loading={false} error={state.error} noun="where this tool is used" onRetry={reload} />
    );
  }
  if (state.data.length === 0) {
    return <EmptyState title="Not used yet" description="No agent version has this tool on its allow-list." />;
  }
  return (
    <table className="data-table">
      <caption className="sr-only">Agent versions that pin this tool</caption>
      <thead>
        <tr>
          <th scope="col">Agent</th>
          <th scope="col">Agent version</th>
          <th scope="col">Pins tool version</th>
        </tr>
      </thead>
      <tbody>
        {state.data.map((u) => (
          <tr key={`${u.agentVersionId}/${u.toolVersionId}`}>
            <td>
              <Link className="text-accent hover:underline" to={`/agent-hub?tab=agents&agent=${encodeURIComponent(u.agentId)}`}>
                {u.agentName}
              </Link>
            </td>
            <td>{`v${u.agentVersionNumber} (${u.agentVersionStatus})`}</td>
            <td>{`v${u.toolVersionNumber}`}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/**
 * A dialog showing where an agent or a tool is used.
 * @param props What to show usage for, and the close handler.
 * @returns A modal with the matching panel.
 */
export function UsageDialog({ kind, id, name, onClose }: { kind: 'agent' | 'tool'; id: string; name: string; onClose(): void }) {
  return (
    <Dialog title={`Where ${name} is used`} onClose={onClose}>
      {kind === 'agent' ? <AgentUsagePanel agentId={id} /> : <ToolUsagePanel toolId={id} />}
    </Dialog>
  );
}
