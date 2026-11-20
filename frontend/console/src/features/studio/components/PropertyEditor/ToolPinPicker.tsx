// File: ToolPinPicker.tsx
// The inspector control for a tool.run node (build-run-tool-step): choose a tool, then pin ONE of its Published
// versions. It follows AgentPinPicker: it reads the catalog only through the injected IToolCatalogClient (never fetch),
// shows every version's number and status but lets only a Published one be chosen, never offers "latest", says plainly when
// the catalog cannot be read (a 403 included) and when the stored pin is missing, not Published or on an archived tool, so a
// pin that will fail the server's save and promotion checks is visible here. When the tool has a newer Published version than
// the pinned one a notice says so and offers an explicit "Switch" button; the pin itself never moves on its own. For a pinned
// Published version it also states what the step does: a read-only or a Write tool (a Write tool changes something outside the platform).
// Updated 2026-11-19 (build-browser-engine): a pinned browser tool (connector BrowserAutomation) says dry runs use a fake browser.

import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import type { IToolCatalogClient, ToolDetail, ToolSummary } from '@/shared/api/IToolCatalogClient';
import { TOOL_ID_KEY, TOOL_VERSION_ID_KEY } from '../../domain/nodeTypes/toolRunNodeType';
import type { GraphNode } from '../../domain/types';

/** Props for the tool pin picker. */
export interface ToolPinPickerProps {
  readonly node: GraphNode;
  readonly toolCatalog: IToolCatalogClient;
  /** The selected project: its tools plus tenant-wide ones are listed. Null or undefined lists every tool the caller can see. */
  readonly projectId?: string | null;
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
 * Renders the tool chooser, the version chooser and the status of the current pin.
 *
 * Steps:
 * 1. Load the tool list once (and again on Retry). Archived tools are left out. Loading, empty, error and 403 each show a message.
 * 2. When a tool is chosen, load its versions. An option reads "v3 - Published" or "v4 - Draft (not selectable)"; Draft options are disabled.
 * 3. Choosing a different tool clears the pinned version, so a version never belongs to another tool.
 * 4. Show a status line for the pin (pinned and Published, not Published, archived tool, or not found), what the tool does to the outside world, and a newer-version notice with an explicit Switch.
 */
export function ToolPinPicker({ node, toolCatalog, projectId, onPropertyChange }: ToolPinPickerProps) {
  const toolId = node.properties[TOOL_ID_KEY] ?? '';
  const versionId = node.properties[TOOL_VERSION_ID_KEY] ?? '';
  const [tools, setTools] = useState<Load<readonly ToolSummary[]>>({ status: 'loading' });
  const [detail, setDetail] = useState<Load<ToolDetail | null>>({ status: 'ready', value: null });
  const [reloadToken, setReloadToken] = useState(0);
  const retry = useCallback(() => setReloadToken((n) => n + 1), []);

  useEffect(() => {
    let cancelled = false;
    setTools({ status: 'loading' });
    toolCatalog
      .listTools({ projectId })
      .then((value) => {
        if (!cancelled) setTools({ status: 'ready', value: value.filter((t) => !t.isArchived) });
      })
      .catch((err: unknown) => {
        if (!cancelled) setTools(toError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [toolCatalog, projectId, reloadToken]);

  useEffect(() => {
    let cancelled = false;
    if (toolId === '') {
      setDetail({ status: 'ready', value: null });
      return undefined;
    }
    setDetail({ status: 'loading' });
    toolCatalog
      .getTool(toolId)
      .then((value) => {
        if (!cancelled) setDetail({ status: 'ready', value });
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        // A 404 means the tool is gone: an empty detail, reported below as "not found". Anything else is an error.
        if (err instanceof ApiError && err.kind === 'not-found') setDetail({ status: 'ready', value: null });
        else setDetail(toError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [toolCatalog, toolId, reloadToken]);

  const chooseTool = (next: string) => {
    onPropertyChange(TOOL_ID_KEY, next);
    onPropertyChange(TOOL_VERSION_ID_KEY, '');
  };

  const toolList = tools.status === 'ready' ? tools.value : [];
  const versions = detail.status === 'ready' && detail.value ? detail.value.versions : [];
  const detailTool = detail.status === 'ready' ? detail.value?.tool : undefined;
  const pinned = versions.find((v) => v.toolVersionId.toLowerCase() === versionId.toLowerCase());
  const toolKnown = toolList.some((t) => t.toolId.toLowerCase() === toolId.toLowerCase());
  const loadFailed = tools.status === 'error' ? tools : detail.status === 'error' ? detail : null;

  let pinStatus: { readonly tone: 'ok' | 'bad' | 'info'; readonly text: string } | null = null;
  if (versionId === '') {
    pinStatus = { tone: 'info', text: toolId === '' ? 'No tool pinned yet. Pick a tool, then a Published version.' : 'No version pinned yet. Pick a Published version.' };
  } else if (detail.status === 'ready') {
    if (!pinned) pinStatus = { tone: 'bad', text: 'The pinned version was not found in the tool catalog. Pick another version.' };
    else if (pinned.status !== 'Published') pinStatus = { tone: 'bad', text: `The pinned version v${pinned.versionNumber} is ${pinned.status}, not Published. A workflow can only run a Published version.` };
    else if (detailTool?.isArchived || pinned.isArchived) pinStatus = { tone: 'bad', text: `${pinned.toolName} has been archived, so this step cannot run. Pin a version of a current tool.` };
    else pinStatus = { tone: 'ok', text: `Pinned to ${pinned.toolName} v${pinned.versionNumber} (Published). This step always runs this exact version.` };
  }

  // The newest Published version, when it is newer than the pinned one (the pin stays until the user switches).
  const newestPublished = versions.filter((v) => v.status === 'Published').reduce<(typeof versions)[number] | undefined>((best, v) => (!best || v.versionNumber > best.versionNumber ? v : best), undefined);
  const newerAvailable = pinned && newestPublished && newestPublished.versionNumber > pinned.versionNumber ? newestPublished : null;

  return (
    <div className="flex flex-col gap-2" data-testid="tool-pin-picker">
      <div className="flex flex-col gap-1">
        <label htmlFor={`prop-${node.nodeId}-${TOOL_ID_KEY}`} className="text-xs text-ink-soft">
          Tool<span className="text-danger"> *</span>
        </label>
        <select id={`prop-${node.nodeId}-${TOOL_ID_KEY}`} className={SELECT_CLASS} value={toolId} disabled={tools.status === 'loading'} onChange={(e) => chooseTool(e.target.value)}>
          <option value="">{tools.status === 'loading' ? 'Loading tools…' : '— choose a tool —'}</option>
          {toolId !== '' && tools.status === 'ready' && !toolKnown && <option value={toolId}>{detailTool ? detailTool.name : `Unknown tool (${toolId})`}</option>}
          {toolList.map((t) => (
            <option key={t.toolId} value={t.toolId}>
              {t.name}
            </option>
          ))}
        </select>
      </div>

      <div className="flex flex-col gap-1">
        <label htmlFor={`prop-${node.nodeId}-${TOOL_VERSION_ID_KEY}`} className="text-xs text-ink-soft">
          Tool version<span className="text-danger"> *</span>
        </label>
        <select
          id={`prop-${node.nodeId}-${TOOL_VERSION_ID_KEY}`}
          className={SELECT_CLASS}
          value={versionId}
          disabled={toolId === '' || detail.status !== 'ready'}
          onChange={(e) => onPropertyChange(TOOL_VERSION_ID_KEY, e.target.value)}
        >
          <option value="">{detail.status === 'loading' ? 'Loading versions…' : '— choose a Published version —'}</option>
          {versionId !== '' && detail.status === 'ready' && !pinned && <option value={versionId}>Pinned version (not found)</option>}
          {versions.map((v) => (
            <option key={v.toolVersionId} value={v.toolVersionId} disabled={v.status !== 'Published'}>
              {v.status === 'Published' ? `v${v.versionNumber} - Published` : `v${v.versionNumber} - ${v.status} (not selectable)`}
            </option>
          ))}
        </select>
      </div>

      {tools.status === 'loading' && (
        <p className="text-xs text-ink-muted" role="status">
          Loading tools…
        </p>
      )}
      {tools.status === 'ready' && toolList.length === 0 && (
        <p className="text-xs text-ink-muted" data-testid="tool-picker-empty">
          No tools exist yet, so there is nothing to pin. A tool needs a Published version before a workflow can use it.
        </p>
      )}
      {toolId !== '' && detail.status === 'ready' && versions.length > 0 && !versions.some((v) => v.status === 'Published') && (
        <p className="text-xs text-ink-muted" data-testid="tool-picker-no-published">
          This tool has no Published version yet, so it cannot be pinned.
        </p>
      )}
      {loadFailed && (
        <div className="flex flex-col gap-1 text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid="tool-picker-error">
          <span>
            {loadFailed.forbidden
              ? 'You do not have permission to view tools, so the tool and version lists cannot be shown. The pinned ids are kept as they are.'
              : 'The tool catalog could not be read.'}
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
          data-testid="tool-pin-status"
          role={pinStatus.tone === 'bad' ? 'alert' : 'status'}
          className={`text-xs px-2 py-1 rounded-sm ${pinStatus.tone === 'bad' ? 'bg-danger-tint text-danger' : pinStatus.tone === 'ok' ? 'bg-success-tint text-success' : 'text-ink-muted'}`}
        >
          {pinStatus.text}
        </p>
      )}
      {newerAvailable && pinned && (
        <div data-testid="tool-newer-version" role="status" className="flex flex-col gap-1 rounded-sm bg-info-tint px-2 py-1 text-xs text-info">
          <span>{`A newer version, v${newerAvailable.versionNumber}, is published. This step stays on v${pinned.versionNumber} until you choose to switch.`}</span>
          <button type="button" className="self-start underline" onClick={() => onPropertyChange(TOOL_VERSION_ID_KEY, newerAvailable.toolVersionId)}>
            {`Switch to v${newerAvailable.versionNumber}`}
          </button>
        </div>
      )}
      {pinned && pinned.status === 'Published' && (
        <p data-testid="tool-side-effect" className="text-xs text-ink-muted">
          {pinned.sideEffect === 'Write' ? 'This tool can change something outside the platform (a Write tool). The step runs it every time it is reached.' : 'This tool only reads (a read-only tool).'}
        </p>
      )}
      {pinned && pinned.status === 'Published' && pinned.connectorType === 'BrowserAutomation' && (
        <p data-testid="tool-browser-note" className="text-xs text-ink-muted">
          This tool drives a web browser. A real run uses a real browser on the Runner. A simulation (dry run) uses a fake browser: nothing is opened or clicked.
        </p>
      )}
      <p className="text-xs text-ink-muted">
        The step runs the pinned version directly, with no model, through the same governed path an agent&apos;s tool call uses. There is no &quot;latest&quot;: publishing a newer version never changes this step.
      </p>
    </div>
  );
}
