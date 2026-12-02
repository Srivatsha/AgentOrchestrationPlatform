// File: useCapabilityUse.ts
// Added 2026-12-02 (build-capabilities-17d). Turns "the capabilities each pinned agent version declares" into the items Studio shows and
// validates: for each capability, its name (from the server's capability list), its connection's name (the connections list, or the
// project's own link rows), and whether the project has an approved link (the project's connection links, `listForProject`). All of it
// comes from existing read routes; nothing is listed in the Console. The reads happen only when some pinned version declares a capability,
// so a workflow with no capability agents makes no extra request. A read that fails leaves its part "not known" (a link that cannot be
// read is never reported as missing); the server's run-time link gate stays the authority.

import { useEffect, useMemo, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentCapability, CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import type { ProjectSideLinkRow } from '@/shared/api/IProjectLinksClient';
import type { CapabilityLinkState, CapabilityUseItem, CapabilityUseModel } from '../domain/validation/capabilityLinks';

/** A read that has not finished (`undefined`), failed (`null`) or finished (the value). */
type Read<T> = T | null | undefined;

/**
 * Decides the link state of one connection for the project.
 * @param connectionId The connection a capability uses, or null for none.
 * @param projectId The project the workflow runs in, or null when none is selected.
 * @param links The project's link rows, or null/undefined when they could not be read or are not read yet.
 * @returns `none` without a connection; `unknown` without a project or readable links; otherwise `approved` (an approved revision exists, even while a change waits), `waiting` (only a first request is waiting) or `missing`.
 */
export function linkStateOf(connectionId: string | null, projectId: string | null, links: Read<readonly ProjectSideLinkRow[]>): CapabilityLinkState {
  if (connectionId === null) return 'none';
  if (projectId === null || !links) return 'unknown';
  const row = links.find((r) => r.connection.id.toLowerCase() === connectionId.toLowerCase());
  if (!row) return 'missing';
  if (row.status === 'Approved' || row.status === 'ChangeWaitingForApproval' || row.approvedRevisionId) return 'approved';
  return row.status === 'WaitingForApproval' ? 'waiting' : 'missing';
}

/**
 * Builds the Can use items of every pinned version.
 * @param capabilities Per lower-case version id: the declared capabilities.
 * @param types The server's capability list (names), or null when it could not be read.
 * @param names Connection id (lower-case) to its name.
 * @param projectId The project the workflow runs in, or null.
 * @param links The project's link rows, or null/undefined when not readable.
 * @returns The model: items per version, in declaration order.
 */
export function buildCapabilityUse(
  capabilities: ReadonlyMap<string, readonly AgentCapability[]>,
  types: readonly CapabilityType[] | null,
  names: ReadonlyMap<string, string>,
  projectId: string | null,
  links: Read<readonly ProjectSideLinkRow[]>,
): CapabilityUseModel {
  const byVersion = new Map<string, readonly CapabilityUseItem[]>();
  for (const [versionId, caps] of capabilities) {
    byVersion.set(
      versionId,
      caps.map<CapabilityUseItem>((c) => ({
        capabilityKey: c.capabilityKey,
        capabilityName: types?.find((t) => t.key === c.capabilityKey)?.name ?? c.capabilityKey,
        connectionId: c.connectionId,
        connectionName: c.connectionId ? (names.get(c.connectionId.toLowerCase()) ?? null) : null,
        link: linkStateOf(c.connectionId, projectId, links),
      })),
    );
  }
  return { byVersion };
}

/**
 * React hook: the Can use model for the open graph.
 * @param capabilities The capabilities of each pinned version (from `useAgentVersionInfo`).
 * @param projectId The project the workflow runs in (the URL's project), or null for "All projects".
 * @returns The model, or undefined while the reads it needs are still running (so no warning flashes before the answer).
 * @remarks
 * Steps:
 * 1. Do nothing (no request) unless some pinned version declares a capability.
 * 2. Read the capability list once, the connections once (for names), and, with a project, that project's links; reload the links when the project changes.
 * 3. A failed read becomes "not known" (null): names fall back to the key or to "this connection", and an unreadable link list never produces a warning.
 * 4. Build the items from what was read, and return them once the reads have all finished (either way).
 */
export function useCapabilityUse(capabilities: ReadonlyMap<string, readonly AgentCapability[]>, projectId: string | null): CapabilityUseModel | undefined {
  const { capabilityTypesClient, connectionsClient, projectLinksClient } = useClients();
  const needed = useMemo(() => [...capabilities.values()].some((c) => c.length > 0), [capabilities]);
  const [types, setTypes] = useState<Read<CapabilityType[]>>(undefined);
  const [connections, setConnections] = useState<Read<Map<string, string>>>(undefined);
  const [links, setLinks] = useState<Read<ProjectSideLinkRow[]>>(undefined);

  useEffect(() => {
    if (!needed) return undefined;
    let cancelled = false;
    capabilityTypesClient.listTypes().then((v) => !cancelled && setTypes(v), () => !cancelled && setTypes(null));
    connectionsClient.listConnections({}).then(
      (list) => !cancelled && setConnections(new Map(list.map((c) => [c.connectionId.toLowerCase(), c.name]))),
      () => !cancelled && setConnections(null),
    );
    return () => {
      cancelled = true;
    };
  }, [needed, capabilityTypesClient, connectionsClient]);

  useEffect(() => {
    setLinks(undefined);
    if (!needed || !projectId) return undefined;
    let cancelled = false;
    projectLinksClient.listForProject(projectId).then((v) => !cancelled && setLinks(v), () => !cancelled && setLinks(null));
    return () => {
      cancelled = true;
    };
  }, [needed, projectId, projectLinksClient]);

  return useMemo(() => {
    if (!needed) return undefined;
    const settled = types !== undefined && connections !== undefined && (!projectId || links !== undefined);
    if (!settled) return undefined;
    // Link rows also name their connection, so a connection the caller cannot list is still named when it is linked.
    const names = new Map(connections ?? []);
    for (const row of links ?? []) if (!names.has(row.connection.id.toLowerCase())) names.set(row.connection.id.toLowerCase(), row.connection.name);
    return buildCapabilityUse(capabilities, types, names, projectId, links);
  }, [needed, types, connections, links, projectId, capabilities]);
}
