/**
 * File: ToolsTab.tsx
 * Added 2026-11-13 (build-library-console). The Agent Hub's Tools tab: name, owning project, latest version,
 * status and Where used. Tools carry NO owner on the server (there is no owner column), so unlike agents this
 * table has no Owner column and none is invented. "Show archived" and the Archive/Unarchive buttons appear only
 * for holders of `tools.archive` (Admin only); asking the server for archived tools without it would
 * be a 403, so the page never asks. New tool needs `tools.manage`.
 * Updated 2026-11-15 (owner): a subtle "Changes data" badge beside the name of a tool whose latest version has the Write
 * side effect (from the list when it carries it, else from one detail read per tool).
 */
import { useEffect, useState } from 'react';
import { Pager } from '@/shared/ui/Pager';
import { useClients } from '@/shared/api/ClientProvider';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';
import type { ToolSideEffect, ToolSummary } from '@/shared/api/IToolCatalogClient';
import { ChangesDataBadge } from './OperationBadges';
import { Button, EmptyState } from '@/shared/ui';
import { IconPlus, IconStudio } from '@/shared/ui/icons';
import { CreateItemDialog } from './CreateItemDialog';
import { HubLoadNotice, ProjectCell, StatusPill, hubStatusOf, latestVersionLabel } from './HubParts';
import { ToolArchiveControls } from './ToolArchiveControls';
import { UsageDialog } from './UsagePanels';
import { useAgentHubAccess } from './useAgentHubAccess';

/**
 * The Tools tab.
 * @param props The project filter from the URL and the open-editor callback.
 * @returns The tools table with its states, the archived toggle, the create dialog and the usage dialog.
 * @remarks
 * Steps:
 * 1. Load ONE server page of tools (page and page size from the URL); `includeArchived` is sent only when the toggle is on, and the toggle exists only with `tools.archive`.
 * 2. Show loading, then a 403 note or an error with Retry, then an empty state, then the table.
 * 3. New tool creates through the client and opens the editor on the new id.
 * 4. Archive and Unarchive reload the list; Where used opens the usage dialog.
 */
export function ToolsTab({ projectId, onOpen }: { projectId: string | null; onOpen(toolId: string): void }) {
  const { toolCatalogClient } = useClients();
  const { canCreateTool, canArchiveTool } = useAgentHubAccess();
  const [showArchived, setShowArchived] = useState(false);
  const includeArchived = canArchiveTool && showArchived;
  const {
    items: tools,
    paging,
    isLoading,
    error,
    refresh: reload,
  } = usePagedQuery<ToolSummary>((page, pageSize) => toolCatalogClient.listToolsPage({ projectId, includeArchived }, page, pageSize), [toolCatalogClient, projectId, includeArchived], {
    resetKey: `${projectId ?? ''}|${includeArchived}`,
    failureMessage: 'Could not load this.',
  });
  const [creating, setCreating] = useState(false);
  const [usageFor, setUsageFor] = useState<{ id: string; name: string } | null>(null);
  const [sideEffects, setSideEffects] = useState<Record<string, ToolSideEffect>>({});

  // The list does not yet carry the side effect, so read each tool on the VISIBLE page once (never the whole list); a failed read just shows no badge.
  useEffect(() => {
    if (tools.length === 0) return;
    let cancelled = false;
    for (const t of tools) {
      if (t.latestSideEffect !== undefined || t.latestVersionNumber === null) continue;
      toolCatalogClient
        .getTool(t.toolId)
        .then((d) => {
          const latest = [...d.versions].sort((a, b) => b.versionNumber - a.versionNumber)[0];
          if (!cancelled && latest) setSideEffects((m) => ({ ...m, [t.toolId]: latest.sideEffect }));
        })
        .catch(() => undefined);
    }
    return () => {
      cancelled = true;
    };
  }, [tools, toolCatalogClient]);

  return (
    <section aria-label="Tools" className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-ink-soft">What an agent may call. Each tool uses a connector and, if needed, a credential scope by name.</p>
        <div className="flex flex-wrap items-center gap-3">
          {canArchiveTool && (
            <label className="flex items-center gap-2 text-sm text-ink">
              <input type="checkbox" checked={showArchived} onChange={(e) => setShowArchived(e.target.checked)} />
              Show archived
            </label>
          )}
          {canCreateTool && (
            <Button variant="primary" onClick={() => setCreating(true)}>
              <IconPlus size={16} />
              New tool
            </Button>
          )}
        </div>
      </div>
      <HubLoadNotice loading={isLoading} error={error} noun="tools" onRetry={reload} />
      {!isLoading && !error && tools.length === 0 && (
        <EmptyState
          icon={<IconStudio size={28} />}
          title="No tools yet"
          description={canCreateTool ? 'Create a tool, choose its connector and input schema, then publish a version so an agent can use it.' : 'No tools have been created yet.'}
        />
      )}
      {!error && tools.length > 0 && (
        <div className="overflow-x-auto rounded-md border border-line bg-surface">
          <table className="data-table">
            <caption className="sr-only">Tools</caption>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Project</th>
                <th scope="col">Latest version</th>
                <th scope="col">Status</th>
                <th scope="col">Where used</th>
                {canArchiveTool && <th scope="col">Actions</th>}
              </tr>
            </thead>
            <tbody>
              {tools.map((t) => (
                <tr key={t.toolId} className={t.isArchived ? 'text-ink-muted' : undefined}>
                  <td>
                    <div className="flex flex-wrap items-center gap-2">
                      <button type="button" className="text-left font-medium text-accent hover:underline focus-visible:underline" onClick={() => onOpen(t.toolId)}>
                        {t.name}
                      </button>
                      <ChangesDataBadge sideEffect={t.latestSideEffect ?? sideEffects[t.toolId] ?? 'ReadOnly'} />
                    </div>
                    {t.description && <div className="max-w-md truncate text-xs text-ink-muted">{t.description}</div>}
                  </td>
                  <td>
                    <ProjectCell name={t.projectName} projectId={t.projectId} />
                  </td>
                  <td className="tabular-nums">{latestVersionLabel(t)}</td>
                  <td>
                    <StatusPill status={hubStatusOf(t)} />
                  </td>
                  <td>
                    <Button size="sm" aria-label={`Where ${t.name} is used`} onClick={() => setUsageFor({ id: t.toolId, name: t.name })}>
                      Where used
                    </Button>
                  </td>
                  {canArchiveTool && (
                    <td>
                      <ToolArchiveControls tool={t} onChanged={reload} />
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
          <Pager paging={paging} label="Tools pages" className="border-t border-line px-3" />
        </div>
      )}
      {creating && (
        <CreateItemDialog
          kind="tool"
          defaultProjectId={projectId}
          onClose={() => setCreating(false)}
          onCreate={async (v) => {
            const created = await toolCatalogClient.createTool({ projectId: v.projectId, name: v.name, description: v.description });
            setCreating(false);
            onOpen(created.toolId);
          }}
        />
      )}
      {usageFor && <UsageDialog kind="tool" id={usageFor.id} name={usageFor.name} onClose={() => setUsageFor(null)} />}
    </section>
  );
}
