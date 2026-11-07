/**
 * File: WorkflowReleasePage.test.tsx
 * Component tests for the workflow release page with the client INTERFACES faked: loading, not-found,
 * error and 403 states; the tab held in the URL (default, deep link, unknown value, clicking a tab,
 * "Promote..." from Versions); the Live config tab (environment from the URL, structure and JSON);
 * the Promotions tab read-only for a user who cannot promote and the server's maker-checker refusal
 * shown verbatim for one who can; the injectable can-promote seam; and the deep links back to Studio
 * and on to Runs.
 */
import { describe, expect, it, vi, type Mock } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { WorkflowReleasePage } from './WorkflowReleasePage';
import { ClientProvider } from '../../clients/ClientProvider';
import { AuthContextTestHarness } from '../../auth/testHarness';
import type { Session } from '../../auth/AuthContext';
import { ApiError } from '../../api/errors';
import { PromoteRuleProvider } from '../useCanPromote';
import type { IPromotionClient, PromotionResult } from '../../studio/api/promotionClient';
import type { ITriggersClient } from '../../studio/api/triggersClient';
import type { IVersionsClient, PromotionOverview, VersionSummary } from '../../studio/api/versionsClient';
import type { IWorkflowDefinitionClient, WorkflowDefinitionSummary } from '../../studio/api/workflowDefinitionClient';
import type { WorkflowGraph } from '../../studio/domain/types';

const graph: WorkflowGraph = { startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'terminal', displayName: 'Start', properties: { k: '1' } }], edges: [] };

const WORKFLOW: WorkflowDefinitionSummary = { workflowId: 'wf-1', name: 'Claims intake', description: null, projectId: null, createdAtUtc: '' };

/**
 * Builds a session of the given role.
 * @param role The role.
 * @returns A complete session.
 */
const sessionOf = (role: Session['role']): Session => ({ userId: 'user-9', tenantId: 't', role, expiresAtUtc: new Date('2099-01-01T00:00:00Z') });

/**
 * Builds a version summary.
 * @param n The version number.
 * @param over Fields to override.
 * @returns A complete summary.
 */
const v = (n: number, over: Partial<VersionSummary> = {}): VersionSummary => ({
  versionId: `v-${n}`,
  versionNumber: n,
  status: 'Draft',
  authorId: 'user-1',
  authorDisplayName: 'Dev User',
  createdAtUtc: '2026-11-01T10:00:00',
  environments: [],
  isHead: false,
  ...over,
});

const OVERVIEW: PromotionOverview = {
  environments: [
    { environment: 'Dev', versionId: 'v-1', versionNumber: 1, promotedAtUtc: '2026-11-01T09:00:00', requiresSeparateApprover: false },
    { environment: 'Stage', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: true },
  ],
  history: [{ action: 'Promote', environment: 'Dev', fromVersionNumber: null, toVersionNumber: 1, performedBy: 'u-2', performedByDisplayName: 'Reviewer', performedAtUtc: '2026-11-01T09:00:00' }],
};

/** Shows the current URL so tests can assert the tab is held in it. */
function LocationProbe() {
  const location = useLocation();
  return <output data-testid="url">{`${location.pathname}${location.search}`}</output>;
}

interface Setup {
  url?: string;
  role?: Session['role'];
  getWorkflow?: IWorkflowDefinitionClient['getWorkflow'];
  promote?: IPromotionClient['promote'];
  rule?: (s: Session | null) => boolean;
}

/**
 * Renders the page with faked clients at `url`, signed in as `role`.
 * @param setup Overrides for the URL, role, workflow lookup, promote call, and an injected promote rule.
 * @returns The fake promotion client, for assertions on its calls.
 */
function renderPage({ url = '/release/workflows/wf-1', role = 'Operator', getWorkflow, promote, rule }: Setup = {}) {
  const versions = [v(2, { isHead: true }), v(1, { status: 'Promoted', environments: ['Dev'] })];
  const versionsClient: IVersionsClient = {
    listVersions: vi.fn(async () => versions),
    getVersion: vi.fn(async (_w, id) => ({ version: versions.find((x) => x.versionId === id)!, graph })),
    getHead: vi.fn(async () => null),
    restoreVersion: vi.fn(async () => ({ version: v(3, { isHead: true }), graph })),
    getPromotionOverview: vi.fn(async () => OVERVIEW),
    getPromotionCheck: vi.fn(async () => ({ issues: [], credentialScopes: [] })),
  };
  const promotionClient: IPromotionClient = {
    promote: promote ?? vi.fn(async (): Promise<PromotionResult> => ({ kind: 'done' })),
    rollback: vi.fn(async (): Promise<PromotionResult> => ({ kind: 'done' })),
  };
  const triggersClient: ITriggersClient = {
    list: vi.fn(async () => []),
    createCron: vi.fn(),
    createWebhook: vi.fn(),
    setEnabled: vi.fn(),
  };
  const workflowDefinitionClient = { getWorkflow: getWorkflow ?? vi.fn(async () => WORKFLOW) } as unknown as IWorkflowDefinitionClient;
  const tree = (
    <ClientProvider clients={{ versionsClient, promotionClient, triggersClient, workflowDefinitionClient }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route
            path="/release/workflows/:workflowId"
            element={
              <>
                <WorkflowReleasePage />
                <LocationProbe />
              </>
            }
          />
        </Routes>
      </MemoryRouter>
    </ClientProvider>
  );
  render(<AuthContextTestHarness session={sessionOf(role)}>{rule ? <PromoteRuleProvider rule={rule}>{tree}</PromoteRuleProvider> : tree}</AuthContextTestHarness>);
  return { promotionClient, versionsClient };
}

describe('WorkflowReleasePage states', () => {
  it('shows a loading state, then the workflow name', async () => {
    renderPage();
    expect(screen.getByText('Loading workflow…')).toBeTruthy();
    expect(await screen.findByRole('heading', { name: 'Claims intake' })).toBeTruthy();
  });

  it('says so when the workflow is not found', async () => {
    renderPage({ getWorkflow: async () => null });
    expect(await screen.findByText('This workflow was not found.')).toBeTruthy();
  });

  it('shows the server error message', async () => {
    renderPage({
      getWorkflow: async () => {
        throw new ApiError('Registry unavailable.', 500, 'unknown');
      },
    });
    expect((await screen.findByRole('alert')).textContent).toBe('Registry unavailable.');
  });

  it('explains a 403 as a permission problem', async () => {
    renderPage({
      getWorkflow: async () => {
        throw new ApiError('Forbidden', 403, 'forbidden');
      },
    });
    expect((await screen.findByRole('alert')).textContent).toBe('You do not have permission to view this workflow.');
  });

  it('shows an empty Versions tab when nothing was ever saved', async () => {
    const { versionsClient } = renderPage({ url: '/release/workflows/wf-1?tab=versions' });
    (versionsClient.listVersions as Mock).mockResolvedValue([]);
    fireEvent.click(await screen.findByRole('tab', { name: 'Promotions' }));
    fireEvent.click(screen.getByRole('tab', { name: 'Versions' }));
    expect(await screen.findByText(/No versions yet/)).toBeTruthy();
  });

  it('shows the panel error when a tab fails to load (a 403 from the Registry reads as its message)', async () => {
    const { versionsClient } = renderPage({ url: '/release/workflows/wf-1?tab=versions' });
    (versionsClient.listVersions as Mock).mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden'));
    fireEvent.click(await screen.findByRole('tab', { name: 'Promotions' }));
    fireEvent.click(screen.getByRole('tab', { name: 'Versions' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Forbidden');
  });
});

describe('WorkflowReleasePage tabs held in the URL', () => {
  it('defaults to Live config, and falls back to it for an unknown tab value', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=nonsense' });
    expect((await screen.findByRole('tab', { name: 'Live config' })).getAttribute('aria-selected')).toBe('true');
  });

  it('opens the tab named in the URL (deep link)', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=triggers' });
    expect((await screen.findByRole('tab', { name: 'Triggers' })).getAttribute('aria-selected')).toBe('true');
    expect(await screen.findByTestId('triggers-panel')).toBeTruthy();
  });

  it('writes the chosen tab to the URL', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('tab', { name: 'Versions' }));
    expect(screen.getByTestId('url').textContent).toBe('/release/workflows/wf-1?tab=versions');
    expect(await screen.findByLabelText('Versions')).toBeTruthy();
    fireEvent.click(screen.getByRole('tab', { name: 'Promotions' }));
    expect(screen.getByTestId('url').textContent).toBe('/release/workflows/wf-1?tab=promotions');
  });

  it('"Promote..." on a version opens Promotions with that version in the URL and selected', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=versions' });
    fireEvent.click(within(await screen.findByTestId('version-row-1')).getByRole('button', { name: 'Promote…' }));
    expect(screen.getByTestId('url').textContent).toBe('/release/workflows/wf-1?tab=promotions&version=v-1');
    expect(await screen.findByText('Promote v1 to Stage')).toBeTruthy();
  });
});

describe('WorkflowReleasePage live config', () => {
  it('shows the promoted definition of the environment in the URL, read-only, as structure and as JSON', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=live&env=Dev' });
    expect(await screen.findByTestId('readonly-graph')).toBeTruthy();
    expect(screen.getByText(/Dev runs v1/)).toBeTruthy();
    expect(screen.queryByRole('textbox')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'JSON' }));
    expect(screen.getByTestId('live-config-json').textContent).toContain('"startNodeId": "a"');
  });

  it('says nothing is live for an environment with nothing promoted, and switching writes env to the URL', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=live' });
    await screen.findByTestId('readonly-graph');
    fireEvent.click(screen.getByRole('button', { name: /Stage/ }));
    expect((await screen.findByTestId('nothing-live')).textContent).toContain('Nothing is live in Stage');
    expect(screen.getByTestId('url').textContent).toContain('env=Stage');
  });
});

describe('WorkflowReleasePage promotions and permissions', () => {
  it('lets a user who can promote act, and shows a maker-checker refusal from the server verbatim', async () => {
    const promote = vi.fn(async (): Promise<PromotionResult> => ({ kind: 'maker-checker-rejected', message: 'Approver must differ from author.' }));
    renderPage({ url: '/release/workflows/wf-1?tab=promotions', promote });
    fireEvent.click(await screen.findByText('Promote v2 to Stage'));
    fireEvent.click(screen.getByText('Confirm promote'));
    expect((await screen.findByRole('alert')).textContent).toContain('Refused by maker-checker: Approver must differ from author.');
    expect(promote).toHaveBeenCalledTimes(1);
  });

  it('is read-only for a Viewer: history and live state show, no Promote or Rollback buttons, and nothing can be sent', async () => {
    const { promotionClient } = renderPage({ url: '/release/workflows/wf-1?tab=promotions', role: 'Viewer' });
    expect((await screen.findByTestId('promotions-read-only')).textContent).toContain('Read-only');
    expect(screen.getByTestId('env-Dev').textContent).toContain('Live: v1');
    expect(screen.getByRole('table', { name: 'Promotion history' }).textContent).toContain('Reviewer');
    expect(screen.queryByText(/^Promote v/)).toBeNull();
    expect(screen.queryByText(/^Rollback/)).toBeNull();
    expect(promotionClient.promote).not.toHaveBeenCalled();
  });

  it('takes its answer from the one injectable rule, not from the role directly', async () => {
    renderPage({ url: '/release/workflows/wf-1?tab=promotions', role: 'Admin', rule: () => false });
    expect(await screen.findByTestId('promotions-read-only')).toBeTruthy();
    expect(screen.queryByText(/^Promote v/)).toBeNull();
  });
});

describe('WorkflowReleasePage deep links', () => {
  it('links back to the draft in Studio and on to this workflow in Runs', async () => {
    renderPage();
    expect((await screen.findByTestId('open-in-studio')).getAttribute('href')).toBe('/workflow-studio?workflowId=wf-1');
    expect(screen.getByTestId('view-runs').getAttribute('href')).toBe('/runs?workflowId=wf-1');
  });

  it('restoring a version says a NEW draft was made, nothing live changed, and offers the draft in Studio', async () => {
    const { versionsClient } = renderPage({ url: '/release/workflows/wf-1?tab=versions' });
    fireEvent.click(within(await screen.findByTestId('version-row-1')).getByText('Restore'));
    fireEvent.click(screen.getByText('Confirm restore'));
    await waitFor(() => expect(versionsClient.restoreVersion).toHaveBeenCalledWith('wf-1', 'v-1'));
    expect((await screen.findByTestId('restored-note')).textContent).toContain('Restored as v3, a new draft. Nothing live changed.');
  });
});
