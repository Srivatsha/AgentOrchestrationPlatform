// File: projectContextLoader.ts
// Added 2026-11-29 (17e). Loads the open project's named things for the Studio assistant through the narrow read clients the
// Studio pickers already use (work queues, agent catalog, tool catalog, project connection links, assets). It adds no endpoint.
// Each list loads on its own: one that fails or is slow is left empty and the others carry on, so the assistant is never blocked.
// Only this project's items are kept (the project's own, plus tenant-wide agents, tools and assets that the pickers also offer),
// and only approved connections.

import type { IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import type { IAssetClient } from '@/shared/api/IAssetClient';
import type { IProjectLinksClient } from '@/shared/api/IProjectLinksClient';
import type { IQueueClient } from '@/shared/api/IQueueClient';
import type { IToolCatalogClient } from '@/shared/api/IToolCatalogClient';
import type { ContextVersioned, ProjectContextData } from '../../domain/aiEditing/projectContext';

/** The read clients the loader needs; injected so tests can supply fakes. */
export interface ProjectContextClients {
  readonly queues: Pick<IQueueClient, 'listQueues'>;
  readonly agents: Pick<IAgentCatalogClient, 'listAgents'>;
  readonly tools: Pick<IToolCatalogClient, 'listTools'>;
  readonly links: Pick<IProjectLinksClient, 'listForProject'>;
  readonly assets: Pick<IAssetClient, 'listAssets'>;
}

/** The longest one list may take before it is given up on. */
const LIST_TIMEOUT_MS = 5000;

/** Runs one load with a timeout; any failure or timeout yields `fallback`. */
async function settle<T>(load: () => Promise<T>, fallback: T): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    return await Promise.race([load(), new Promise<T>((resolve) => { timer = setTimeout(() => resolve(fallback), LIST_TIMEOUT_MS); })]);
  } catch {
    return fallback;
  } finally {
    if (timer !== undefined) clearTimeout(timer);
  }
}

/** True for an item that belongs to the project, or is tenant-wide: only an explicit null project counts as tenant-wide; a missing field means exclude (S6). */
function inScope(itemProjectId: string | null | undefined, projectId: string): boolean {
  return itemProjectId === null || itemProjectId === projectId;
}

/**
 * Loads the five lists for one project.
 *
 * Steps:
 * 1. Start all five reads together, each guarded so a failure or timeout gives an empty list.
 * 2. Keep only items in scope for `projectId` (queues must be the project's own), drop archived agents and tools, and keep only
 *    Approved connection links.
 * 3. Map each to the small shape the context module uses (ids stay in memory for resolving; the text builder never prints them).
 */
export async function loadProjectContextData(clients: ProjectContextClients, projectId: string): Promise<ProjectContextData> {
  const [queues, agents, tools, links, assets] = await Promise.all([
    settle(() => clients.queues.listQueues(projectId), []),
    settle(() => clients.agents.listAgents(projectId), []),
    settle(() => clients.tools.listTools({ projectId }), []),
    settle(() => clients.links.listForProject(projectId), []),
    settle(() => clients.assets.listAssets(projectId), []),
  ]);
  const versioned = (id: string, name: string, publishedVersionId: string | null | undefined, publishedVersionNumber: number | null | undefined): ContextVersioned => ({
    id,
    name,
    publishedVersionId: publishedVersionId ?? null,
    publishedVersionNumber: publishedVersionNumber ?? null,
  });
  return {
    queues: queues.filter((q) => q.projectId === projectId).map((q) => ({ id: q.queueId, name: q.name })),
    agents: agents
      .filter((a) => inScope(a.projectId, projectId) && (a as { isArchived?: boolean }).isArchived !== true)
      .map((a) => versioned(a.agentId, a.name, (a as { latestPublishedVersionId?: string | null }).latestPublishedVersionId, a.latestPublishedVersionNumber)),
    tools: tools
      .filter((t) => inScope(t.projectId, projectId) && !t.isArchived)
      .map((t) => versioned(t.toolId, t.name, t.latestPublishedVersionId, t.latestPublishedVersionNumber)),
    connections: links.filter((l) => l.status === 'Approved').map((l) => ({ name: l.connection.name, typeKey: l.connection.typeKey })),
    assets: assets.filter((a) => inScope(a.projectId, projectId)).map((a) => ({ name: a.name, assetType: a.assetTypeName })),
  };
}
