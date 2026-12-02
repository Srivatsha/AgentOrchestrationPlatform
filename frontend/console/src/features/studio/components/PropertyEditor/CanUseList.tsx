// File: CanUseList.tsx
// Added 2026-12-02 (build-capabilities-17d). The "Can use" list of an agent step's inspector: what the pinned agent version may use, for
// example "Browser on Vendor Portal", "SQL on DemoLab ERP", "Calculate", each with a tick when this project has an approved link to the
// connection, or a warning icon when it has not. When a link is missing a plain warning follows ("This project has no approved link to
// Vendor Portal." with a "Link it in Projects" link to the project's Connections tab). The items come from `CapabilityUseModel`, the very
// model the validate step reads (capabilityLinks.ts), so the list and the Validation panel always say the same thing. Nothing is listed
// here: names come from the server's capability list and the connections routes. The list is read-only; the agent's capabilities are edited in Agent Hub.

import { Link } from 'react-router-dom';
import { IconCheck, IconInfo } from '@/shared/ui/icons';
import { AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY } from '../../domain/nodeTypes/agentInvokeNodeType';
import { linkWarningText, needsLink, type CapabilityUseItem, type CapabilityUseModel } from '../../domain/validation/capabilityLinks';
import type { GraphNode } from '../../domain/types';

/** Props of {@link CanUseList}. */
export interface CanUseListProps {
  readonly node: GraphNode;
  /** What each pinned version can use; undefined while it is loading or not needed. */
  readonly model: CapabilityUseModel | undefined;
  /** The project the workflow runs in (for the "Link it in Projects" link), or null. */
  readonly projectId: string | null;
}

/**
 * The line for one item: "Browser on Vendor Portal" or just "Calculate".
 * @param item The item.
 * @returns The capability name, then "on" and the connection's name when it uses one.
 */
export function lineText(item: CapabilityUseItem): { name: string; connection: string | null } {
  return { name: item.capabilityName, connection: item.connectionId === null ? null : (item.connectionName ?? 'a connection') };
}

/**
 * The Can use list.
 * @param props See {@link CanUseListProps}.
 * @returns The list and its link warnings, or nothing when this is not an agent step with a known pinned version.
 * @remarks
 * Steps:
 * 1. Render only for an agent step whose pinned version the model knows.
 * 2. One row per capability; an icon shows the link state (tick for approved or no connection, warning for missing or waiting, info when not known) and words say the same, so colour is never the only signal.
 * 3. For each connection without an approved link add the shared warning sentence and a link to the project's Connections tab (Projects).
 */
export function CanUseList({ node, model, projectId }: CanUseListProps) {
  if (node.nodeType !== AGENT_INVOKE_TYPE_ID) return null;
  const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
  const items = versionId === '' ? undefined : model?.byVersion.get(versionId);
  if (!items) return null;
  const projectLink = projectId ? `/projects/${encodeURIComponent(projectId)}?tab=connections` : '/projects';
  return (
    <div className="flex flex-col gap-1" data-testid="can-use-list">
      <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Can use</h3>
      {items.length === 0 ? (
        <p className="text-xs text-ink-muted">This agent version uses only its tools.</p>
      ) : (
        <ul className="flex flex-col gap-1" aria-label="What this agent can use">
          {items.map((item) => {
            const line = lineText(item);
            const problem = needsLink(item);
            return (
              <li key={item.capabilityKey} className="flex items-center gap-2 text-sm" data-link={item.link}>
                <span className={problem ? 'text-danger' : item.link === 'unknown' ? 'text-ink-muted' : 'text-success'}>{problem ? <IconInfo size={16} /> : item.link === 'unknown' ? <IconInfo size={16} /> : <IconCheck size={16} />}</span>
                <span>
                  {line.name}
                  {line.connection !== null && (
                    <>
                      {' on '}
                      <strong>{line.connection}</strong>
                    </>
                  )}
                  {problem && <span className="sr-only"> (no approved link)</span>}
                </span>
              </li>
            );
          })}
        </ul>
      )}
      {items.filter(needsLink).map((item) => (
        <p key={`warn-${item.capabilityKey}`} role="alert" className="rounded-sm bg-warning-tint px-2 py-1 text-xs text-warning" data-testid="can-use-warning">
          {linkWarningText(item)}{' '}
          <Link className="underline" to={projectLink}>
            Link it in Projects
          </Link>
        </p>
      ))}
    </div>
  );
}
