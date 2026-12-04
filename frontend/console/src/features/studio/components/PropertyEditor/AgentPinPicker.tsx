// File: AgentPinPicker.tsx
// The inspector control for an agent.invoke node: choose an agent, then pin ONE of its Published
// versions. It reads the catalog only through the injected narrow IAgentCatalogClient (never fetch),
// shows every version's number and status but lets only Published ones be chosen, and never offers
// "latest". It states plainly when the catalog cannot be read (including a 403: the agents.view
// permission) and when the stored pin is missing from the catalog or not Published, so a pin that
// will fail promotion is visible here rather than discovered later. For a pinned Published version it
// also shows that version's tool-call caps, read-only (AgentToolCallCaps).
// Updated 2026-11-13 (build-library-console): when the agent has a newer Published version than the pinned
// one, a notice says so and offers an explicit "Switch" button; the pin itself never moves on its own.

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { AgentCatalogDetail, AgentCatalogSummary, IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { AGENT_ID_KEY, AGENT_VERSION_ID_KEY } from '../../domain/nodeTypes/agentInvokeNodeType';
import type { GraphNode } from '../../domain/types';
import { AgentToolCallCaps } from './AgentToolCallCaps';
import { CanCallList } from './CanCallList';

/** Props for the agent pin picker. */
export interface AgentPinPickerProps {
  readonly node: GraphNode;
  readonly agentCatalog: IAgentCatalogClient;
  readonly onPropertyChange: (key: string, value: string) => void;
}

/** A load that is in flight, finished, or failed (with the reason the user needs). */
type Load<T> = { readonly status: 'loading' } | { readonly status: 'ready'; readonly value: T } | { readonly status: 'error'; readonly forbidden: boolean };

const SELECT_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/**
 * Turns a thrown value into a load error.
 * @param err Whatever the client rejected with.
 * @returns An error state; `forbidden` is true only for an ApiError of kind `forbidden` (403).
 */
function toError(err: unknown): { readonly status: 'error'; readonly forbidden: boolean } {
  return { status: 'error', forbidden: err instanceof ApiError && err.kind === 'forbidden' };
}

/**
 * Renders the agent chooser, the version chooser and the status of the current pin.
 *
 * Steps:
 * 1. Load the agent list once (and again on Retry). Loading, empty, error and 403 each show a message.
 * 2. When an agent is chosen, load its versions. A version's option reads "v3 - Published" or
 *    "v4 - Draft (not selectable)"; Draft options are disabled so only a Published version can be pinned.
 * 3. Choosing a different agent clears the pinned version, so a version never belongs to another agent.
 * 4. Show a status line for the pin: pinned and Published, not Published, or not found in the catalog.
 */
export function AgentPinPicker({ node, agentCatalog, onPropertyChange }: AgentPinPickerProps) {
  const agentId = node.properties[AGENT_ID_KEY] ?? '';
  const versionId = node.properties[AGENT_VERSION_ID_KEY] ?? '';
  const [agents, setAgents] = useState<Load<readonly AgentCatalogSummary[]>>({ status: 'loading' });
  const [detail, setDetail] = useState<Load<AgentCatalogDetail | null>>({ status: 'ready', value: null });
  const [reloadToken, setReloadToken] = useState(0);
  const retry = useCallback(() => setReloadToken((n) => n + 1), []);

  useEffect(() => {
    let cancelled = false;
    setAgents({ status: 'loading' });
    agentCatalog
      .listAgents()
      .then((value) => {
        if (!cancelled) setAgents({ status: 'ready', value });
      })
      .catch((err: unknown) => {
        if (!cancelled) setAgents(toError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [agentCatalog, reloadToken]);

  useEffect(() => {
    let cancelled = false;
    if (agentId === '') {
      setDetail({ status: 'ready', value: null });
      return undefined;
    }
    setDetail({ status: 'loading' });
    agentCatalog
      .getAgent(agentId)
      .then((value) => {
        if (!cancelled) setDetail({ status: 'ready', value });
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        // A 404 means the agent is gone: an empty detail, reported below as "not found". Anything else is an error.
        if (err instanceof ApiError && err.kind === 'not-found') setDetail({ status: 'ready', value: null });
        else setDetail(toError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [agentCatalog, agentId, reloadToken]);

  const chooseAgent = (next: string) => {
    onPropertyChange(AGENT_ID_KEY, next);
    onPropertyChange(AGENT_VERSION_ID_KEY, '');
  };

  const agentList = agents.status === 'ready' ? agents.value : [];
  const versions = detail.status === 'ready' && detail.value ? detail.value.versions : [];
  const pinned = versions.find((v) => v.agentVersionId.toLowerCase() === versionId.toLowerCase());
  const agentKnown = agentList.some((a) => a.agentId.toLowerCase() === agentId.toLowerCase());
  const loadFailed = agents.status === 'error' ? agents : detail.status === 'error' ? detail : null;

  let pinStatus: { readonly tone: 'ok' | 'bad' | 'info'; readonly text: string } | null = null;
  if (versionId === '') {
    pinStatus = { tone: 'info', text: agentId === '' ? 'No agent pinned yet. Pick an agent, then a Published version.' : 'No version pinned yet. Pick a Published version.' };
  } else if (detail.status === 'ready') {
    if (!pinned) pinStatus = { tone: 'bad', text: 'The pinned version was not found in the agent catalog. Pick another version.' };
    else if (pinned.status !== 'Published') pinStatus = { tone: 'bad', text: `The pinned version v${pinned.versionNumber} is ${pinned.status}, not Published. A workflow can only run a Published version.` };
    else pinStatus = { tone: 'ok', text: `Pinned to ${pinned.agentName} v${pinned.versionNumber} (Published). This step always runs this exact version.` };
  }

  // The newest Published version, when it is newer than the pinned one (the pin stays until the user switches).
  const newestPublished = versions.filter((v) => v.status === 'Published').reduce<(typeof versions)[number] | undefined>((best, v) => (!best || v.versionNumber > best.versionNumber ? v : best), undefined);
  const newerAvailable = pinned && newestPublished && newestPublished.versionNumber > pinned.versionNumber ? newestPublished : null;

  return (
    <div className="flex flex-col gap-2" data-testid="agent-pin-picker">
      <div className="flex flex-col gap-1">
        <label htmlFor={`prop-${node.nodeId}-${AGENT_ID_KEY}`} className="text-xs text-ink-soft">
          Agent<span className="text-danger"> *</span>
        </label>
        <select
          id={`prop-${node.nodeId}-${AGENT_ID_KEY}`}
          className={SELECT_CLASS}
          value={agentId}
          disabled={agents.status === 'loading'}
          onChange={(e) => chooseAgent(e.target.value)}
        >
          <option value="">{agents.status === 'loading' ? 'Loading agents…' : '— choose an agent —'}</option>
          {agentId !== '' && agents.status === 'ready' && !agentKnown && (
            <option value={agentId}>{detail.status === 'ready' && detail.value ? detail.value.agent.name : `Unknown agent (${agentId})`}</option>
          )}
          {agentList.map((a) => (
            <option key={a.agentId} value={a.agentId}>
              {a.name}
            </option>
          ))}
        </select>
      </div>

      <div className="flex flex-col gap-1">
        <label htmlFor={`prop-${node.nodeId}-${AGENT_VERSION_ID_KEY}`} className="text-xs text-ink-soft">
          Agent version<span className="text-danger"> *</span>
        </label>
        <select
          id={`prop-${node.nodeId}-${AGENT_VERSION_ID_KEY}`}
          className={SELECT_CLASS}
          value={versionId}
          disabled={agentId === '' || detail.status !== 'ready'}
          onChange={(e) => onPropertyChange(AGENT_VERSION_ID_KEY, e.target.value)}
        >
          <option value="">{detail.status === 'loading' ? 'Loading versions…' : '— choose a Published version —'}</option>
          {versionId !== '' && detail.status === 'ready' && !pinned && <option value={versionId}>Pinned version (not found)</option>}
          {versions.map((v) => (
            <option key={v.agentVersionId} value={v.agentVersionId} disabled={v.status !== 'Published'}>
              {v.status === 'Published' ? `v${v.versionNumber} - Published` : `v${v.versionNumber} - ${v.status} (not selectable)`}
            </option>
          ))}
        </select>
      </div>

      {agents.status === 'loading' && (
        <p className="text-xs text-ink-muted" role="status">
          Loading agents…
        </p>
      )}
      {agents.status === 'ready' && agentList.length === 0 && (
        <p className="text-xs text-ink-muted" data-testid="agent-picker-empty">
          No agents exist yet, so there is nothing to pin. An agent needs a Published version before a workflow can use it.
        </p>
      )}
      {agentId !== '' && detail.status === 'ready' && versions.length > 0 && !versions.some((v) => v.status === 'Published') && (
        <p className="text-xs text-ink-muted" data-testid="agent-picker-no-published">
          This agent has no Published version yet, so it cannot be pinned.
        </p>
      )}
      {loadFailed && (
        <div className="flex flex-col gap-1 text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="agent-picker-error">
          <span>
            {loadFailed.forbidden
              ? 'You do not have permission to view agents (agents.view), so the agent and version lists cannot be shown. The pinned ids are kept as they are.'
              : 'The agent catalog could not be read.'}
          </span>
          {!loadFailed.forbidden && (
            <button type="button" onClick={retry} className="self-start underline">
              Retry
            </button>
          )}
        </div>
      )}
      {pinStatus && (
        <p
          data-testid="agent-pin-status"
          role={pinStatus.tone === 'bad' ? 'alert' : 'status'}
          className={`text-xs px-2 py-1 rounded-sm ${pinStatus.tone === 'bad' ? 'bg-danger-tint text-danger' : pinStatus.tone === 'ok' ? 'bg-success-tint text-success' : 'text-ink-muted'}`}
        >
          {pinStatus.text}
        </p>
      )}
      {newerAvailable && pinned && (
        <div data-testid="agent-newer-version" role="status" className="flex flex-col gap-1 rounded-sm bg-info-tint px-2 py-1 text-xs text-info">
          <span>{`A newer version, v${newerAvailable.versionNumber}, is published. This step stays on v${pinned.versionNumber} until you choose to switch.`}</span>
          <button type="button" className="self-start underline" onClick={() => onPropertyChange(AGENT_VERSION_ID_KEY, newerAvailable.agentVersionId)}>
            {`Switch to v${newerAvailable.versionNumber}`}
          </button>
        </div>
      )}
      {pinned && pinned.status === 'Published' && <AgentToolCallCaps version={pinned} agentCatalog={agentCatalog} />}
      {pinned && pinned.status === 'Published' && <CanCallList agentCatalog={agentCatalog} versionId={pinned.agentVersionId} />}
      <p className="text-xs text-ink-muted">
        The agent can only call the tools on the pinned version&apos;s allow-list. There is no &quot;latest&quot;: publishing a newer version never changes this step.
      </p>
    </div>
  );
}
