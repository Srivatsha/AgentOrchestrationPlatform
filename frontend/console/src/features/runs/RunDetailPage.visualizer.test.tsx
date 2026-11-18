/**
 * File: RunDetailPage.visualizer.test.tsx
 * Component tests for the run visualizer on the run detail page (build-run-visualizer). Client INTERFACES are
 * faked, never the network. Covers: the graph of the pinned version (and that a run on v1 still shows v1 after
 * v2 is promoted), the status overlay, linked selection both ways through `?step=`, the step details drawer
 * (Previous, Next, arrow keys, Escape, approval details), and the graph pane's loading, empty, error, 404 and
 * 403 states (including a person who has runs.view but not workflows.view, who still reads the timeline).
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { RunDetailPage } from './RunDetailPage';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { PERMISSIONS } from '@/features/auth/permissions';
import { FakeApprovalClient } from '@/shared/test/fakeClients';
import { makeApprovalDetail, makeApprovalTask } from '@/shared/test/approvalFixtures';
import { makeRun, makeStep, makeStepDetails, makeTimeline, VIZ_GRAPH } from '@/shared/test/runFixtures';
import type { IVersionsClient, VersionDetail } from '@/features/studio/api/versionsClient';
import type { IWorkflowLayoutClient } from '@/features/studio/api/workflowLayoutClient';
import type { IApprovalClient } from '@/shared/api/IApprovalClient';
import type { WorkflowGraph } from '@/features/studio/domain/types';
import type { RunTimelineDto } from '@/features/studio/domain/runs/runView';

const RUN_ID = '0f420654-ddab-4ae9-b7af-233099a94048';

/** Shows the current URL search so a test can read `?step=`. */
function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location-search">{location.search}</output>;
}

/** Builds a version detail around a graph. */
function version(versionId: string, versionNumber: number, graph: WorkflowGraph): VersionDetail {
  return {
    version: { versionId, versionNumber, status: 'Promoted', authorId: 'u', authorDisplayName: null, createdAtUtc: '2026-01-01T00:00:00Z', environments: [], isHead: false },
    graph,
  };
}

interface Setup {
  versions?: Partial<IVersionsClient>;
  timeline?: RunTimelineDto;
  runOver?: Parameters<typeof makeRun>[0];
  initialEntry?: string;
  permissions?: readonly string[];
  approvalClient?: IApprovalClient;
  layout?: IWorkflowLayoutClient;
}

/** Renders the page at /runs/:runId with faked clients. */
function renderPage({ versions = {}, timeline = makeTimeline(), runOver = {}, initialEntry = `/runs/${RUN_ID}`, permissions = [PERMISSIONS.runsView], approvalClient, layout }: Setup = {}) {
  const versionsClient: IVersionsClient = {
    listVersions: vi.fn(),
    getVersion: vi.fn(async (_w: string, versionId: string) => version(versionId, 1, VIZ_GRAPH)),
    getHead: vi.fn(),
    restoreVersion: vi.fn(),
    getPromotionOverview: vi.fn(),
    getPromotionCheck: vi.fn(),
    ...versions,
  };
  const layoutClient: IWorkflowLayoutClient = layout ?? { load: vi.fn(async () => null), save: vi.fn() };
  const session = { userId: 'u-1', tenantId: 't-1', expiresAtUtc: new Date('2099-01-01T00:00:00Z') };
  render(
    <AuthContextTestHarness session={session} permissions={permissions}>
      <ClientProvider
        clients={{
          workflowRunReadClient: { listRuns: vi.fn(), getRunDetail: vi.fn(async () => makeRun({ workflowVersionId: 'ver-1', workflowVersionNumber: 1, ...runOver })) },
          runTimelineClient: { getTimeline: vi.fn(async () => timeline) },
          runStepDetailsClient: { getStepDetails: vi.fn(async (_r: string, nodeId: string, visit: number) => makeStepDetails({ nodeId, visit })) },
          versionsClient,
          workflowLayoutClient: layoutClient,
          ...(approvalClient ? { approvalClient } : {}),
        }}
      >
        <MemoryRouter initialEntries={[initialEntry]}>
          <Routes>
            <Route
              path="/runs/:runId"
              element={
                <>
                  <RunDetailPage />
                  <LocationProbe />
                </>
              }
            />
          </Routes>
        </MemoryRouter>
      </ClientProvider>
    </AuthContextTestHarness>,
  );
  return { versionsClient, layoutClient };
}

/** A paused run: intake and check done, approve waiting on a person. */
function pausedTimeline(): RunTimelineDto {
  return makeTimeline({
    status: 'Paused',
    nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Succeeded', 1), makeStep('approve', 'WaitingOnApproval', 2)],
    approval: { approvalTaskId: 'task-1', nodeId: 'approve', assigneeRule: 'role:Approver', createdAt: new Date().toISOString(), slaDeadline: new Date(Date.now() + 3_600_000).toISOString(), slaBreached: false },
  });
}

describe('Run visualizer: the graph of the pinned version', () => {
  it('draws the graph of the exact version the run executed, read-only, with the overlay', async () => {
    const { versionsClient } = renderPage({ timeline: pausedTimeline(), runOver: { status: 'Paused' } });
    await screen.findByTestId('node-intake');
    expect(versionsClient.getVersion).toHaveBeenCalledWith('wf-1', 'ver-1');
    expect(versionsClient.getHead).not.toHaveBeenCalled();
    expect(screen.getByRole('img', { name: 'Run graph canvas (read-only)' })).toBeInTheDocument();
    expect(screen.queryByTestId('node-port-intake')).toBeNull();
    await waitFor(() => expect(screen.getByTestId('node-run-approve')).toHaveAttribute('data-run-visual', 'waiting-approval'));
    expect(screen.getByTestId('node-run-intake')).toHaveAttribute('data-run-visual', 'done');
    expect(screen.getByTestId('node-run-done')).toHaveAttribute('data-run-visual', 'not-reached');
    expect(screen.getByTestId('edge-e-check-approve')).toHaveAttribute('data-run-edge', 'taken');
    expect(screen.getByTestId('edge-e-check-fix')).toHaveAttribute('data-run-edge', 'untaken');
  });

  it('shows a legend entry for every state and both edge styles', async () => {
    renderPage();
    const legend = await screen.findByTestId('run-graph-legend');
    for (const id of ['done', 'running', 'waiting-approval', 'waiting-timer', 'retrying', 'failed', 'cancelled', 'not-reached', 'edge-taken', 'edge-untaken']) {
      expect(within(legend).getByTestId(`legend-${id}`)).toBeInTheDocument();
    }
  });

  it('still shows version 1 for a run on v1 after v2 has been promoted', async () => {
    const v1Only: WorkflowGraph = { startNodeId: 'oldStep', nodes: [{ nodeId: 'oldStep', nodeType: 'toolkit.http', displayName: 'Old step', properties: {} }], edges: [] };
    const v2Graph: WorkflowGraph = { startNodeId: 'newStep', nodes: [{ nodeId: 'newStep', nodeType: 'toolkit.http', displayName: 'New step', properties: {} }], edges: [] };
    const store = new Map([
      ['ver-1', version('ver-1', 1, v1Only)],
      ['ver-2', version('ver-2', 2, v2Graph)],
    ]);
    const { versionsClient } = renderPage({
      versions: {
        getVersion: vi.fn(async (_w: string, id: string) => store.get(id)!),
        getHead: vi.fn(async () => store.get('ver-2')!),
        getPromotionOverview: vi.fn(async () => ({ environments: [{ environment: 'Dev', versionId: 'ver-2', versionNumber: 2, promotedAtUtc: null, requiresSeparateApprover: false }], history: [] })),
      },
      runOver: { workflowVersionId: 'ver-1', workflowVersionNumber: 1 },
    });
    await screen.findByTestId('node-oldStep');
    expect(screen.queryByTestId('node-newStep')).toBeNull();
    expect(versionsClient.getVersion).toHaveBeenCalledWith('wf-1', 'ver-1');
    expect(versionsClient.getVersion).not.toHaveBeenCalledWith('wf-1', 'ver-2');
    expect(versionsClient.getHead).not.toHaveBeenCalled();
    expect(versionsClient.getPromotionOverview).not.toHaveBeenCalled();
    expect(screen.getByTestId('run-graph-caption')).toHaveTextContent('Version v1');
  });

  it('uses the saved layout positions when there is one', async () => {
    const layout: IWorkflowLayoutClient = {
      load: vi.fn(async () => ({ positions: new Map([['intake', { x: 333, y: 222 }]]), direction: 'horizontal' as const })),
      save: vi.fn(),
    };
    renderPage({ layout });
    const node = await screen.findByTestId('node-intake');
    expect(node.getAttribute('transform')).toBe('translate(333, 222)');
    expect(screen.getByTestId('run-graph-caption')).toHaveTextContent('layout saved in Studio');
  });

  it('falls back to automatic layout when the layout cannot be read', async () => {
    renderPage({ layout: { load: vi.fn(async () => { throw new ApiError('nope', 500, 'unknown'); }), save: vi.fn() } });
    await screen.findByTestId('node-intake');
    expect(screen.getByTestId('run-graph-caption')).toHaveTextContent('automatic layout');
  });
});

describe('Run visualizer: graph pane states', () => {
  it('shows a loading state while the version is read, with the timeline already visible', async () => {
    renderPage({ versions: { getVersion: vi.fn(() => new Promise<VersionDetail>(() => undefined)) }, timeline: pausedTimeline() });
    expect(await screen.findByTestId('run-graph-loading')).toBeInTheDocument();
    expect(await screen.findByTestId('run-node-steps')).toBeInTheDocument();
  });

  it('shows an empty state for a version with no steps', async () => {
    renderPage({ versions: { getVersion: vi.fn(async () => version('ver-1', 1, { startNodeId: '', nodes: [], edges: [] })) } });
    expect(await screen.findByTestId('run-graph-empty')).toHaveTextContent('This version has no steps');
  });

  it('shows an error state for a failed read, and keeps the timeline', async () => {
    renderPage({ versions: { getVersion: vi.fn(async () => { throw new ApiError('Registry unavailable', 500, 'unknown'); }) }, timeline: pausedTimeline() });
    const pane = await screen.findByTestId('run-graph-error');
    expect(pane).toHaveTextContent('The graph could not be loaded');
    expect(pane).toHaveTextContent('Registry unavailable');
    expect(await screen.findByTestId('run-node-steps')).toBeInTheDocument();
  });

  it('says the version is not visible on a 404', async () => {
    renderPage({ versions: { getVersion: vi.fn(async () => { throw new ApiError('not found', 404, 'not-found'); }) } });
    expect(await screen.findByTestId('run-graph-error')).toHaveTextContent('The graph could not be found');
  });

  it('explains a 403 on workflows.view in words while the run and timeline stay readable', async () => {
    renderPage({
      versions: { getVersion: vi.fn(async () => { throw new ApiError('forbidden', 403, 'forbidden'); }) },
      timeline: pausedTimeline(),
      permissions: [PERMISSIONS.runsView],
    });
    const pane = await screen.findByTestId('run-graph-error');
    expect(pane).toHaveTextContent('The graph is not available to you');
    expect(pane).toHaveTextContent('workflows.view');
    expect(await screen.findByTestId('run-node-steps')).toBeInTheDocument();
    expect(screen.queryByText(/do not have permission to view this run\./)).toBeNull();
  });
});

describe('Run visualizer: linked selection', () => {
  it('a click on a node sets ?step=, highlights its timeline entry and opens the drawer', async () => {
    renderPage({ timeline: pausedTimeline() });
    fireEvent.click(await screen.findByTestId('node-check'));
    await waitFor(() => expect(screen.getByTestId('location-search')).toHaveTextContent('?step=check'));
    expect(screen.getByTestId('run-step-check')).toHaveAttribute('data-selected', 'true');
    expect(screen.getByTestId('run-step-intake')).not.toHaveAttribute('data-selected');
    expect(screen.getByTestId('node-check')).toHaveAttribute('aria-pressed', 'true');
    expect(await screen.findByTestId('run-step-drawer')).toBeInTheDocument();
  });

  it('a click on a timeline entry highlights the node and sets ?step=, without opening the drawer', async () => {
    renderPage({ timeline: pausedTimeline() });
    await screen.findByTestId('node-intake');
    fireEvent.click(await screen.findByTestId('run-step-button-approve-1'));
    await waitFor(() => expect(screen.getByTestId('node-approve')).toHaveAttribute('aria-pressed', 'true'));
    expect(screen.getByTestId('location-search')).toHaveTextContent('?step=approve');
    expect(screen.queryByTestId('run-step-drawer')).toBeNull();
  });

  it('opens with the step from the URL already highlighted on both sides', async () => {
    renderPage({ timeline: pausedTimeline(), initialEntry: `/runs/${RUN_ID}?step=intake` });
    await screen.findByTestId('node-intake');
    await waitFor(() => expect(screen.getByTestId('node-intake')).toHaveAttribute('aria-pressed', 'true'));
    expect(screen.getByTestId('run-step-intake')).toHaveAttribute('data-selected', 'true');
  });

  it('clears the selection when the empty canvas is clicked', async () => {
    renderPage({ timeline: pausedTimeline(), initialEntry: `/runs/${RUN_ID}?step=intake` });
    await screen.findByTestId('node-intake');
    fireEvent.click(screen.getByTestId('canvas-background'));
    await waitFor(() => expect(screen.getByTestId('location-search')).toHaveTextContent(/^$/));
  });
});

describe('Run visualizer: step details drawer', () => {
  it('opens from the Step details button on the first step and walks forward and back', async () => {
    renderPage({ timeline: pausedTimeline() });
    await screen.findByTestId('node-intake');
    fireEvent.click(screen.getByTestId('run-step-details'));
    const drawer = await screen.findByTestId('run-step-drawer');
    expect(within(drawer).getByTestId('drawer-title')).toHaveTextContent('Intake');
    expect(within(drawer).getByTestId('drawer-position')).toHaveTextContent('Step 1 of 3');
    expect(within(drawer).getByTestId('drawer-previous')).toBeDisabled();
    fireEvent.click(within(drawer).getByTestId('drawer-next'));
    await waitFor(() => expect(screen.getByTestId('drawer-title')).toHaveTextContent('Check'));
    expect(screen.getByTestId('node-check')).toHaveAttribute('aria-pressed', 'true');
    fireEvent.click(screen.getByTestId('drawer-next'));
    await waitFor(() => expect(screen.getByTestId('drawer-position')).toHaveTextContent('Step 3 of 3'));
    expect(screen.getByTestId('drawer-next')).toBeDisabled();
    fireEvent.click(screen.getByTestId('drawer-previous'));
    await waitFor(() => expect(screen.getByTestId('drawer-title')).toHaveTextContent('Check'));
  });

  it('moves with the arrow keys and closes with Escape, returning focus to the button', async () => {
    renderPage({ timeline: pausedTimeline() });
    await screen.findByTestId('node-intake');
    const button = screen.getByTestId('run-step-details');
    button.focus();
    fireEvent.click(button);
    const drawer = await screen.findByTestId('run-step-drawer');
    await waitFor(() => expect(drawer).toHaveFocus());
    fireEvent.keyDown(drawer, { key: 'ArrowRight' });
    await waitFor(() => expect(screen.getByTestId('drawer-title')).toHaveTextContent('Check'));
    fireEvent.keyDown(drawer, { key: 'ArrowLeft' });
    await waitFor(() => expect(screen.getByTestId('drawer-title')).toHaveTextContent('Intake'));
    fireEvent.keyDown(drawer, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByTestId('run-step-drawer')).toBeNull());
    expect(button).toHaveFocus();
  });

  it('shows timing, the result summary and a failed step error, and the step own input', async () => {
    const timeline = makeTimeline({
      isTerminal: true,
      status: 'Failed',
      outcome: 'Failed',
      nodes: [
        makeStep('intake', 'Succeeded', 0),
        makeStep('check', 'Succeeded', 1, { summary: 'Matched rule 2' }),
        makeStep('fix', 'Failed', 2, { errorCategory: 'ToolFailure', errorMessage: 'HTTP 502 from claims-api' }),
      ],
    });
    renderPage({ timeline, runOver: { status: 'Failed' } });
    await screen.findByTestId('node-check');
    fireEvent.click(screen.getByTestId('node-check'));
    expect(await screen.findByTestId('drawer-summary')).toHaveTextContent('Matched rule 2');
    expect(screen.getByTestId('drawer-timing')).toHaveTextContent('Took');
    expect(await screen.findByTestId('drawer-step-input-json')).toHaveTextContent('claimId');
    fireEvent.click(screen.getByTestId('node-fix'));
    expect(await screen.findByTestId('drawer-error')).toHaveTextContent('ToolFailure');
    expect(screen.getByTestId('drawer-error')).toHaveTextContent('HTTP 502 from claims-api');
  });

  it('shows the run input on the first step', async () => {
    renderPage({ timeline: pausedTimeline() });
    await screen.findByTestId('node-intake');
    fireEvent.click(screen.getByTestId('run-step-details'));
    expect(await screen.findByTestId('drawer-run-input')).toBeInTheDocument();
  });

  it('says plainly that a node the run never reached has no recorded step, and Next goes to the first step', async () => {
    renderPage({ timeline: pausedTimeline() });
    fireEvent.click(await screen.findByTestId('node-done'));
    expect(await screen.findByTestId('drawer-not-reached')).toBeInTheDocument();
    expect(screen.getByTestId('drawer-status')).toHaveTextContent('Not reached');
    fireEvent.click(screen.getByTestId('drawer-next'));
    await waitFor(() => expect(screen.getByTestId('drawer-title')).toHaveTextContent('Intake'));
  });

  it('shows the pending approval: real assignee, SLA and that it waits for a decision', async () => {
    const task = makeApprovalTask({ taskId: 'task-1', nodeId: 'approve', assignee: 'Approver' });
    renderPage({
      timeline: pausedTimeline(),
      permissions: [PERMISSIONS.runsView, PERMISSIONS.approvalsResolve],
      approvalClient: new FakeApprovalClient([task], undefined, { details: { 'task-1': makeApprovalDetail(task) } }),
    });
    fireEvent.click(await screen.findByTestId('node-approve'));
    const section = await screen.findByTestId('drawer-approval');
    await waitFor(() => expect(section).toHaveTextContent('Role Approver'));
    expect(screen.getByTestId('drawer-decision')).toHaveTextContent('Waiting for a decision');
    // One Input section only: the server's step input already carries the output of the step before.
    expect(screen.queryByTestId('drawer-input')).not.toBeInTheDocument();
  });

  it('shows the decision, resolver and comment of a decided approval step', async () => {
    const decided = makeApprovalTask({
      taskId: 'task-9',
      runId: RUN_ID,
      nodeId: 'approve',
      status: 'Resolved',
      decision: 'Approved',
      resolvedBy: 'u-2',
      resolvedByName: 'Jordan Lee',
      comment: 'Looks right',
      resolvedAt: new Date('2026-01-01T00:05:00Z'),
    });
    const timeline = makeTimeline({
      isTerminal: true,
      status: 'Completed',
      outcome: 'Succeeded',
      finalNodeId: 'done',
      nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Succeeded', 1), makeStep('approve', 'Succeeded', 2), makeStep('done', 'Succeeded', 3)],
    });
    renderPage({
      timeline,
      runOver: { status: 'Completed', outputPayloadJson: '{"ok":true}' },
      permissions: [PERMISSIONS.runsView, PERMISSIONS.approvalsResolve],
      approvalClient: new FakeApprovalClient([], undefined, { resolved: [decided] }),
    });
    fireEvent.click(await screen.findByTestId('node-approve'));
    await waitFor(() => expect(screen.getByTestId('drawer-decision')).toHaveTextContent('Approved'));
    const section = screen.getByTestId('drawer-approval');
    expect(section).toHaveTextContent('Jordan Lee');
    expect(section).toHaveTextContent('Looks right');
    fireEvent.click(screen.getByTestId('node-done'));
    expect(await screen.findByTestId('drawer-run-output')).toBeInTheDocument();
  });

  it('the final step drawer says the run output was withheld', async () => {
    const timeline = makeTimeline({
      isTerminal: true,
      status: 'Completed',
      outcome: 'Succeeded',
      finalNodeId: 'done',
      nodes: [makeStep('intake', 'Succeeded', 0), makeStep('check', 'Succeeded', 1), makeStep('approve', 'Succeeded', 2), makeStep('done', 'Succeeded', 3)],
    });
    renderPage({ timeline, runOver: { status: 'Completed', outputPayloadJson: null, outputWithheld: true } });
    fireEvent.click(await screen.findByTestId('node-done'));
    expect(await screen.findByTestId('drawer-run-output-withheld')).toHaveTextContent('Run output withheld: it could not be shown safely.');
    expect(screen.queryByTestId('drawer-run-output')).not.toBeInTheDocument();
  });

  it('falls back to the timeline rule for a viewer who may not use approvals', async () => {
    renderPage({ timeline: pausedTimeline(), permissions: [PERMISSIONS.runsView] });
    fireEvent.click(await screen.findByTestId('node-approve'));
    expect(await screen.findByTestId('drawer-approval-fallback')).toHaveTextContent('role:Approver');
  });
});

describe('Run visualizer: layout of the page', () => {
  it('has a keyboard-operable divider and a collapsible timeline', async () => {
    renderPage({ timeline: pausedTimeline() });
    await screen.findByTestId('node-intake');
    const divider = screen.getByTestId('run-divider');
    expect(divider).toHaveAttribute('role', 'separator');
    const before = Number(divider.getAttribute('aria-valuenow'));
    fireEvent.keyDown(divider, { key: 'ArrowLeft' });
    expect(Number(divider.getAttribute('aria-valuenow'))).toBeGreaterThan(before);
    fireEvent.click(screen.getByTestId('timeline-collapse'));
    expect(screen.queryByTestId('run-timeline-pane')).toBeNull();
    expect(screen.getByTestId('run-graph-pane')).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('timeline-expand'));
    expect(screen.getByTestId('run-timeline-pane')).toBeInTheDocument();
  });
});
