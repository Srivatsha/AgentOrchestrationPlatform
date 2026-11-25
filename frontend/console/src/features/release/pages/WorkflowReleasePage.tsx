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
 *
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader (with breadcrumbs), Toolbar and the shared Tabs (still `?tab=`).
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/environments`).
 * Updated 2026-11-20 (build-console-polish part 2a): the page is a detail page on the shared DetailPageLayout: breadcrumb "Environments / name",
 * a white header (name, a chip for what is live, "project, latest version" subtitle, Open draft in Studio and Runs top right), the four tabs as
 * underline tabs attached to the header, and a Details card (workflow id, project, the version live in each environment). Promote and Rollback
 * stay inside the Promotions tab with their permission, confirm and disabled-reason behaviour untouched. Presentational only.
 */
import { useEffect, useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { ApiError } from '@/shared/api/errors';
import { useAuth } from '@/features/auth/AuthContext';
import { useClients } from '@/shared/api/ClientProvider';
import type { WorkflowDefinitionSummary } from '@/features/studio/api/workflowDefinitionClient';
import { DetailPageLayout, DetailsCard, buttonClass, type DetailFact } from '@/shared/ui';
import type { EnvironmentState } from '@/features/studio/api/versionsClient';
import { LiveConfigTab } from '../components/LiveConfigTab';
import { PromotionPanel } from '../components/PromotionPanel';
import { TriggersPanel } from '../components/TriggersPanel';
import { VersionHistoryPanel } from '../components/VersionHistoryPanel';
import { IconKey, IconProjects, IconRelease } from '@/shared/ui/icons';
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
  const { workflowDefinitionClient, versionsClient, promotionClient, triggersClient, queueClient } = useClients();
  const canPromote = useCanPromote();
  const [header, setHeader] = useState<Header>({ kind: 'loading' });
  const [refreshKey, setRefreshKey] = useState<string | null>(null);
  const [live, setLive] = useState<{ environments: readonly EnvironmentState[]; latestVersion: number | null } | null>(null);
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

  // What is live per environment and the newest version, for the chip, subtitle and Details card. A failure just leaves them out.
  useEffect(() => {
    let cancelled = false;
    setLive(null);
    Promise.allSettled([versionsClient.getPromotionOverview(workflowId), versionsClient.listVersions(workflowId)]).then(([overview, versions]) => {
      if (cancelled) return;
      setLive({
        environments: overview.status === 'fulfilled' ? overview.value.environments : [],
        latestVersion: versions.status === 'fulfilled' && versions.value.length > 0 ? Math.max(...versions.value.map((x) => x.versionNumber)) : null,
      });
    });
    return () => {
      cancelled = true;
    };
  }, [versionsClient, workflowId, refreshKey]);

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

  const liveEnvs = (live?.environments ?? []).filter((e) => e.versionNumber !== null);
  const chip = live === null ? undefined : liveEnvs.length > 0 ? { label: `Live in ${liveEnvs.map((e) => e.environment).join(', ')}`, tone: 'success' as const } : { label: 'Not live yet', tone: 'neutral' as const };
  const subtitle = [workflow.projectName ? `Project: ${workflow.projectName}` : null, live?.latestVersion != null ? `Latest version v${live.latestVersion}` : null].filter(Boolean).join(' · ');
  const facts: DetailFact[] = [
    { label: 'Workflow ID', value: workflow.workflowId, mono: true, icon: <IconKey size={14} /> },
    { label: 'Project', value: workflow.projectName ?? 'None', icon: <IconProjects size={14} /> },
    ...(live?.environments ?? []).map((e) => ({
      icon: <IconRelease size={14} />,
      label: `Live in ${e.environment}`,
      value: e.versionNumber !== null ? `v${e.versionNumber}` : 'Nothing yet',
    })),
  ];

  return (
    <DetailPageLayout
      crumbs={[{ label: 'Environments', to: '/release/environments' }]}
      current={workflow.name}
      title={workflow.name}
      chip={chip}
      subtitle={subtitle || undefined}
      subtitleTitle={subtitle}
      actions={
        <>
          <Link to={`/workflow-studio?workflowId=${encodedId}`} className={buttonClass('secondary')} data-testid="open-in-studio">
            Open draft in Studio
          </Link>
          <Link to={`/runs?workflowId=${encodedId}`} className={buttonClass('secondary')} data-testid="view-runs">
            Runs
          </Link>
        </>
      }
      actionsLabel="Workflow links"
      tabs={{ label: 'Release sections', tabs: TABS, value: tab, onChange: (id) => selectTab(id as ReleaseTab) }}
      details={<DetailsCard facts={facts} />}
    >
      <div role="tabpanel" aria-label={TABS.find((t) => t.id === tab)?.label} className="flex flex-col gap-4">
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
        {tab === 'triggers' && <TriggersPanel workflowId={workflow.workflowId} client={triggersClient} projectId={workflow.projectId} queueClient={queueClient} />}
      </div>
    </DetailPageLayout>
  );
}
