/**
 * File: AgentHubLegacyGate.tsx
 * Added 2026-11-25 (build-setup-getting-started). Connections moved from Agent Hub to Configure > Connections (`/connections`). Old links such as
 * `/agent-hub?tab=connectors&section=connections&connection=<id>&ctab=tools&projectId=<id>` must keep working, so this gate sits in front of the
 * Agent Hub page and redirects any of them, keeping every other query parameter (the project scope lives in the URL).
 */
import type { ReactNode } from 'react';
import { Navigate, useLocation } from 'react-router-dom';

/** The `section` values that only ever meant the old Connectors tab. */
const OLD_SECTIONS = new Set(['connections', 'definitions', 'catalog']);

/**
 * Works out where an old Agent Hub URL should go.
 * @param search The query string of the Agent Hub URL (with or without the leading `?`).
 * @returns The new `/connections` URL, or null when the URL is not a connections link and the Agent Hub should render as usual.
 * @remarks
 * Steps:
 * 1. A connections link is one with `tab=connectors`, or a `connection`, `definition` or `section=connections|definitions|catalog` parameter (Agent, Tool and Template tabs never use these).
 * 2. Take every parameter except `tab` and `section`, so `projectId`, `connection`, `ctab`, `add`, `resume`, `connDef`, `connector` and the rest survive.
 * 3. `section=definitions` or `catalog`, a `connector` or `definition` parameter, or a bare `tab=connectors` (the old catalog default) go to the Advanced tab with that section; `section=connections` or an open connection go to the Connections tab.
 */
export function legacyConnectionsTarget(search: string): string | null {
  const params = new URLSearchParams(search);
  const section = params.get('section');
  const isConnectorsTab = params.get('tab') === 'connectors';
  const oldSection = section !== null && OLD_SECTIONS.has(section);
  if (!isConnectorsTab && !oldSection && !params.has('connection') && !params.has('definition')) return null;

  const next = new URLSearchParams(params);
  next.delete('tab');
  next.delete('section');
  const toAdvanced = section === 'definitions' || section === 'catalog' || params.has('definition') || params.has('connector') || (isConnectorsTab && section === null && !params.has('connection') && !params.has('add'));
  if (toAdvanced) {
    next.set('tab', 'advanced');
    next.set('section', section === 'catalog' || params.has('connector') || section === null ? (params.has('definition') ? 'definitions' : 'catalog') : 'definitions');
  }
  const query = next.toString();
  return query ? `/connections?${query}` : '/connections';
}

/**
 * Redirects old connections links, else renders the Agent Hub.
 * @param props `children` is the Agent Hub page.
 * @returns A replace-redirect to `/connections` or the children.
 */
export function AgentHubLegacyGate({ children }: { children: ReactNode }) {
  const { search } = useLocation();
  const target = legacyConnectionsTarget(search);
  return target ? <Navigate to={target} replace /> : <>{children}</>;
}
