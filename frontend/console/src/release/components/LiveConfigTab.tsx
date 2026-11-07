/**
 * File: LiveConfigTab.tsx
 * The "Live config" tab of the workflow release page: what is actually promoted in each environment,
 * read-only. An environment picker (the environments come from the server's promotion overview, none
 * is named here) selects which promoted version to show, either as the structural view
 * (ReadOnlyGraphView) or as its JSON. Nothing here can edit or promote anything.
 */
import { useEffect, useState } from 'react';
import { ApiError } from '../../api/errors';
import type { EnvironmentState, IVersionsClient, VersionDetail } from '../../studio/api/versionsClient';
import { toSaveDraftHttpRequest } from '../../studio/domain/serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../../studio/domain/types';
import { formatWhen } from './versionFormat';
import { ReadOnlyGraphView } from './ReadOnlyGraphView';

/** Props for {@link LiveConfigTab}. */
export interface LiveConfigTabProps {
  readonly workflowId: string;
  readonly versionsClient: IVersionsClient;
  /** The selected environment (from the URL), or null to pick the first that has something live. */
  readonly environment: string | null;
  /** Called when the reader picks another environment. */
  readonly onEnvironmentChange: (environment: string) => void;
}

/**
 * The graph's wire-shape JSON, the same form Studio's config drawer shows (the request-only author id is omitted).
 * @param graph The promoted graph.
 * @returns Pretty-printed JSON.
 */
function liveConfigJson(graph: WorkflowGraph): string {
  const { authorId: _authorId, ...configOnly } = toSaveDraftHttpRequest(graph, '');
  return JSON.stringify(configOnly, null, 2);
}

/** Which presentation of the promoted definition is showing. */
type ViewMode = 'graph' | 'json';

/**
 * Shows the promoted definition of one environment, read-only.
 * @param props See {@link LiveConfigTabProps}.
 * @returns The tab content.
 * @remarks
 * Steps:
 * 1. Load the promotion overview to learn the environments and which version is live in each.
 * 2. Resolve the selected environment (URL value, else the first with something live, else the first).
 * 3. Load that live version's graph and render it as a structural view or as JSON.
 */
export function LiveConfigTab({ workflowId, versionsClient, environment, onEnvironmentChange }: LiveConfigTabProps) {
  const [environments, setEnvironments] = useState<EnvironmentState[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [detail, setDetail] = useState<VersionDetail | null>(null);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [mode, setMode] = useState<ViewMode>('graph');

  useEffect(() => {
    let cancelled = false;
    setEnvironments(null);
    setError(null);
    versionsClient
      .getPromotionOverview(workflowId)
      .then((o) => {
        if (!cancelled) setEnvironments(o.environments);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError || err instanceof Error ? err.message : 'Could not load the live configuration.');
      });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowId]);

  const selected = environments ? (environments.find((e) => e.environment === environment) ?? environments.find((e) => e.versionId !== null) ?? environments[0]) : undefined;
  const liveVersionId = selected?.versionId ?? null;

  useEffect(() => {
    setDetail(null);
    setDetailError(null);
    if (!liveVersionId) return;
    let cancelled = false;
    versionsClient
      .getVersion(workflowId, liveVersionId)
      .then((d) => {
        if (!cancelled) setDetail(d);
      })
      .catch((err: unknown) => {
        if (!cancelled) setDetailError(err instanceof ApiError || err instanceof Error ? err.message : 'Could not load the live version.');
      });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowId, liveVersionId]);

  if (error) {
    return (
      <p role="alert" className="text-sm text-danger">
        {error}
      </p>
    );
  }
  if (!environments) return <p className="text-sm text-ink-soft">Loading live configuration…</p>;
  if (environments.length === 0 || !selected) return <p className="text-sm text-ink-muted">No environments are configured.</p>;

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Environment">
        {environments.map((e) => (
          <button
            key={e.environment}
            type="button"
            aria-pressed={e.environment === selected.environment}
            onClick={() => onEnvironmentChange(e.environment)}
            className={`rounded-sm border px-2.5 py-1 text-xs ${e.environment === selected.environment ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}
          >
            {e.environment}
            <span className="ml-1.5 text-ink-muted">{e.versionNumber === null ? 'not live' : `v${e.versionNumber}`}</span>
          </button>
        ))}
        <div className="flex-1" />
        <div className="flex items-center gap-1" role="group" aria-label="View as">
          <button type="button" aria-pressed={mode === 'graph'} onClick={() => setMode('graph')} className={`rounded-sm border px-2 py-1 text-xs ${mode === 'graph' ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}>
            Structure
          </button>
          <button type="button" aria-pressed={mode === 'json'} onClick={() => setMode('json')} className={`rounded-sm border px-2 py-1 text-xs ${mode === 'json' ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}>
            JSON
          </button>
        </div>
      </div>

      {selected.versionNumber === null ? (
        <p className="rounded-md border border-line bg-surface p-3 text-sm text-ink-soft" role="status" data-testid="nothing-live">
          Nothing is live in {selected.environment}. Promote a saved version on the Promotions tab to make it live.
        </p>
      ) : (
        <>
          <p className="text-xs text-ink-soft">
            {selected.environment} runs v{selected.versionNumber}, promoted {formatWhen(selected.promotedAtUtc)}. This is read-only.
          </p>
          {detailError && (
            <p role="alert" className="text-sm text-danger">
              {detailError}
            </p>
          )}
          {!detail && !detailError && <p className="text-sm text-ink-soft">Loading the live version…</p>}
          {detail && mode === 'graph' && <ReadOnlyGraphView graph={detail.graph} />}
          {detail && mode === 'json' && (
            <pre className="max-h-[28rem] overflow-auto rounded-md border border-line bg-surface p-3 text-xs text-ink" data-testid="live-config-json" aria-label="Live configuration JSON">
              {liveConfigJson(detail.graph)}
            </pre>
          )}
        </>
      )}
    </div>
  );
}
