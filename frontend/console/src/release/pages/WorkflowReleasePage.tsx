/**
 * File: WorkflowReleasePage.tsx
 * The release page for ONE workflow (/release/workflows/:workflowId): what is live per environment,
 * its versions, promotions, and triggers, in four tabs held in the URL (`?tab=live|versions|promotions|
 * triggers`, plus `env=` for the Live tab's environment and `version=` to preselect a version to
 * promote), so a link or a reload restores exactly this view.
 *
 * This is where the lifecycle work that used to crowd Workflow Studio lives. The panels are the same
 * components Studio used (moved, not rewritten). Deep links: "Open draft in Studio" goes back to the
 * editor, "Runs" opens this workflow's runs in the Execution console. Promote / Roll back are offered
 * only when `useCanPromote()` says so; the server still decides and its refusals are shown verbatim.
 */
import { useEffect, useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { ApiError } from '../../api/errors';
import { useAuth } from '../../auth/AuthContext';
import { useClients } from '../../clients/ClientProvider';
import type { WorkflowDefinitionSummary } from '../../studio/api/workflowDefinitionClient';
import { LiveConfigTab } from '../components/LiveConfigTab';
import { PromotionPanel } from '../components/PromotionPanel';
import { TriggersPanel } from '../components/TriggersPanel';
import { VersionHistoryPanel } from '../components/VersionHistoryPanel';
import { useCanPromote } from '../useCanPromote';

/** The tabs, in display order. The id is what the URL carries. */
const TABS = [
  { id: 'live', label: 'Live config' },
  { id: 'versions', label: 'Versions' },
  { id: 'promotions', label: 'Promotions' },
  { id: 'triggers', label: 'Triggers' },
] as const;

/** A tab id. */
export type ReleaseTab = (typeof TABS)[number]['id'];

/**
 * Reads the tab from the URL, falling back to Live config for a missing or unknown value.
 * @param value The raw `tab` parameter.
 * @returns A valid tab id.
 */
export function readTab(value: string | null): ReleaseTab {
  return TABS.find((t) => t.id === value)?.id ?? 'live';
}

/** Loading state of the workflow header. */
type Header = { readonly kind: 'loading' } | { readonly kind: 'ready'; readonly workflow: WorkflowDefinitionSummary } | { readonly kind: 'missing' } | { readonly kind: 'error'; readonly error: ApiError };

/**
 * Renders the workflow release page with explicit loading, not-found, error and permission-denied
 * states, and the four tabs.
 * @returns The page element.
 * @remarks
 * Steps:
 * 1. Resolve the workflow's name (404 is "not found", 403 is a permission message).
 * 2. Read the tab, environment and preselected version from the URL.
 * 3. Render the matching panel with the shared clients; restoring a version, or promoting from the
 *    Versions tab, updates the URL or refreshes the panels rather than keeping hidden state.
 */
export function WorkflowReleasePage() {
  const { workflowId = '' } = useParams<{ workflowId: string }>();
  const [searchParams, setSearchParams] = useSearchParams();
  const { workflowDefinitionClient, versionsClient, promotionClient, triggersClient } = useClients();
  const canPromote = useCanPromote();
  const [header, setHeader] = useState<Header>({ kind: 'loading' });
  const [refreshKey, setRefreshKey] = useState<string | null>(null);
  const [restoredNote, setRestoredNote] = useState<string | null>(null);
  const tab = readTab(searchParams.get('tab'));
  const env = searchParams.get('env');
  const preselectedVersionId = searchParams.get('version');
  const { session } = useAuth();

  useEffect(() => {
    let cancelled = false;
    setHeader({ kind: 'loading' });
    workflowDefinitionClient
      .getWorkflow(workflowId)
      .then((workflow) => {
        if (!cancelled) setHeader(workflow ? { kind: 'ready', workflow } : { kind: 'missing' });
      })
      .catch((err: unknown) => {
        if (!cancelled) setHeader({ kind: 'error', error: err instanceof ApiError ? err : new ApiError('Failed to load the workflow.', null, 'unknown') });
      });
    return () => {
      cancelled = true;
    };
  }, [workflowDefinitionClient, workflowId]);

  /** Switches tab by writing it to the URL (a Back step, so Back returns to the previous tab). */
  function selectTab(next: ReleaseTab): void {
    const params = new URLSearchParams(searchParams);
    params.set('tab', next);
    if (next !== 'promotions') params.delete('version');
    setSearchParams(params);
  }

  /** Writes the Live tab's environment to the URL. */
  function selectEnvironment(next: string): void {
    const params = new URLSearchParams(searchParams);
    params.set('env', next);
    setSearchParams(params, { replace: true });
  }

  /** Opens the Promotions tab with one version preselected (the Versions tab's "Promote..."). */
  function promoteVersion(versionId: string): void {
    const params = new URLSearchParams(searchParams);
    params.set('tab', 'promotions');
    params.set('version', versionId);
    setSearchParams(params);
  }

  if (header.kind === 'loading') return <p className="text-sm text-ink-soft">Loading workflow…</p>;
  if (header.kind === 'error') {
    return (
      <div className="flex flex-col gap-3">
        <p className="text-sm text-danger" role="alert">
          {header.error.status === 403 ? 'You do not have permission to view this workflow.' : header.error.message}
        </p>
        <Link to="/release/environments" className="text-sm text-accent underline">
          Back to environments
        </Link>
      </div>
    );
  }
  if (header.kind === 'missing') {
    return (
      <div className="flex flex-col gap-3">
        <p className="text-sm text-ink-soft" role="status">
          This workflow was not found.
        </p>
        <Link to="/release/environments" className="text-sm text-accent underline">
          Back to environments
        </Link>
      </div>
    );
  }

  const { workflow } = header;
  const encodedId = encodeURIComponent(workflow.workflowId);

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Link to="/release/environments" className="text-xs text-accent underline">
          Back to environments
        </Link>
        <div className="mt-1 flex flex-wrap items-center gap-3">
          <h1 className="text-xl font-display font-semibold text-ink">{workflow.name}</h1>
          <div className="flex-1" />
          <Link to={`/workflow-studio?workflowId=${encodedId}`} className="btn-secondary" data-testid="open-in-studio">
            Open draft in Studio
          </Link>
          <Link to={`/runs?workflowId=${encodedId}`} className="btn-secondary" data-testid="view-runs">
            Runs
          </Link>
        </div>
      </div>

      <div role="tablist" aria-label="Release sections" className="flex gap-1 border-b border-line">
        {TABS.map((t) => (
          <button
            key={t.id}
            type="button"
            role="tab"
            id={`release-tab-${t.id}`}
            aria-selected={tab === t.id}
            aria-controls="release-tabpanel"
            onClick={() => selectTab(t.id)}
            className={`-mb-px border-b-2 px-3 py-1.5 text-sm ${tab === t.id ? 'border-accent text-accent' : 'border-transparent text-ink-soft hover:text-ink'}`}
          >
            {t.label}
          </button>
        ))}
      </div>

      <div role="tabpanel" id="release-tabpanel" aria-labelledby={`release-tab-${tab}`}>
        {tab === 'live' && <LiveConfigTab workflowId={workflow.workflowId} versionsClient={versionsClient} environment={env} onEnvironmentChange={selectEnvironment} />}
        {tab === 'versions' && (
          <div className="flex flex-col gap-2">
            {restoredNote && (
              <p className="rounded-sm bg-accent-tint px-2 py-1 text-xs text-ink" role="status" data-testid="restored-note">
                {restoredNote}{' '}
                <Link to={`/workflow-studio?workflowId=${encodedId}`} className="underline">
                  Open draft in Studio
                </Link>
              </p>
            )}
            <VersionHistoryPanel
              client={versionsClient}
              workflowId={workflow.workflowId}
              refreshKey={refreshKey}
              hasUnsavedChanges={false}
              onRestored={(detail) => {
                setRestoredNote(`Restored as v${detail.version.versionNumber}, a new draft. Nothing live changed.`);
                setRefreshKey(detail.version.versionId);
              }}
              onPromote={promoteVersion}
            />
          </div>
        )}
        {tab === 'promotions' && (
          <PromotionPanel
            versionsClient={versionsClient}
            promotionClient={promotionClient}
            workflowId={workflow.workflowId}
            currentUserId={session?.userId}
            preselectedVersionId={preselectedVersionId}
            refreshKey={refreshKey}
            canPromote={canPromote}
          />
        )}
        {tab === 'triggers' && <TriggersPanel workflowId={workflow.workflowId} client={triggersClient} />}
      </div>
    </div>
  );
}
