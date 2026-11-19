/**
 * File: versionPanels.test.tsx
 * Component tests for the version history and promotion panels (moved with them from Studio to the
 * release console), using fake clients (the HTTP layer is covered by versionLifecycleClients.test.ts).
 * They prove: compare shows a structured diff, restore needs confirmation and loads the NEW version,
 * a maker-checker refusal is shown verbatim (not hidden or retried), and promote/rollback need a
 * second click. The conflict banner and toolbar tests stayed in Studio (StudioToolbar.test.tsx).
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { IPromotionClient, PromotionResult } from '@/features/studio/api/promotionClient';
import type { EnvironmentName, IVersionsClient, PromotionCheck, PromotionOverview, VersionDetail, VersionSummary } from '@/features/studio/api/versionsClient';
import type { WorkflowGraph } from '@/features/studio/domain/types';
import { PromotionPanel } from './PromotionPanel';
import { VersionHistoryPanel } from './VersionHistoryPanel';
import { AuthContextTestHarness } from '@/features/auth/testHarness';

const graphA: WorkflowGraph = { startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'terminal', properties: { k: '1' } }], edges: [] };
const graphB: WorkflowGraph = {
  startNodeId: 'a',
  nodes: [
    { nodeId: 'a', nodeType: 'terminal', properties: { k: '2' } },
    { nodeId: 'b', nodeType: 'terminal', properties: {} },
  ],
  edges: [{ edgeId: 'e1', fromNodeId: 'a', toNodeId: 'b', conditionType: 'Always' }],
};

/**
 * Builds a version summary: a Draft by `Dev User` (user-1) unless overridden.
 * @param n The version number (also used for the id, `v-<n>`).
 * @param over Fields to override.
 * @returns A complete version summary.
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

/**
 * Builds a fake versions client: lists `versions`, returns graphs A/B by id, restores to a new v3, and
 * serves the given (or a default Dev/Staging/Prod) promotion overview and check.
 * @param versions The versions to list.
 * @param overview Optional promotion overview override.
 * @param check Optional promotion check (defaults to no issues and no credentials).
 * @returns The fake client, with `restoreVersion` exposed as a spy.
 */
function fakeVersions(versions: VersionSummary[], overview?: PromotionOverview, check: PromotionCheck = { issues: [], credentialScopes: [] }): IVersionsClient & { restoreVersion: ReturnType<typeof vi.fn> } {
  const graphs: Record<string, WorkflowGraph> = { 'v-1': graphA, 'v-2': graphB };
  return {
    listVersions: async () => versions,
    getVersion: async (_w, id): Promise<VersionDetail> => ({ version: versions.find((x) => x.versionId === id)!, graph: graphs[id] ?? graphA }),
    getHead: async () => null,
    restoreVersion: vi.fn(async (): Promise<VersionDetail> => ({ version: v(3, { isHead: true }), graph: graphA })),
    getPromotionCheck: async () => check,
    getPromotionOverview: async () =>
      overview ?? {
        environments: [
          { environment: 'Dev', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: false },
          { environment: 'Staging', versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover: true },
          { environment: 'Prod', versionId: 'v-1', versionNumber: 1, promotedAtUtc: '2026-11-01T09:00:00', requiresSeparateApprover: true },
        ],
        history: [
          { action: 'Promote', environment: 'Prod', fromVersionNumber: null, toVersionNumber: 1, performedBy: 'u-2', performedByDisplayName: 'Reviewer', performedAtUtc: '2026-11-01T09:00:00' },
        ],
      },
  };
}

describe('VersionHistoryPanel', () => {
  const versions = [v(2, { isHead: true }), v(1, { environments: ['Prod'], status: 'Promoted' })];

  it('lists versions with number, status, author and where each is live', async () => {
    render(<VersionHistoryPanel client={fakeVersions(versions)} workflowId="wf" refreshKey={null} hasUnsavedChanges={false} onRestored={() => {}} onPromote={() => {}} />);
    const row1 = await screen.findByTestId('version-row-1');
    expect(within(row1).getByText('v1')).toBeTruthy();
    expect(within(row1).getByText('Promoted')).toBeTruthy();
    expect(within(row1).getByText('Live in Prod')).toBeTruthy();
    expect(within(row1).getByText(/Dev User/)).toBeTruthy();
    expect(within(screen.getByTestId('version-row-2')).getByText('Latest')).toBeTruthy();
  });

  it('compares two versions and shows added nodes, changed properties and added edges', async () => {
    render(<VersionHistoryPanel client={fakeVersions(versions)} workflowId="wf" refreshKey={null} hasUnsavedChanges={false} onRestored={() => {}} onPromote={() => {}} />);
    fireEvent.click(await within(await screen.findByTestId('version-row-1')).findByText('Compare'));
    fireEvent.click(within(screen.getByTestId('version-row-2')).getByText('Compare with v1'));

    const diff = await screen.findByTestId('graph-diff');
    expect(diff.textContent).toContain('Changes from v1 to v2');
    expect(diff.textContent).toContain('Node b added');
    expect(diff.textContent).toContain('property "k"');
    expect(diff.textContent).toContain('Edge e1 added');
  });

  it('opens a version read-only', async () => {
    render(<VersionHistoryPanel client={fakeVersions(versions)} workflowId="wf" refreshKey={null} hasUnsavedChanges={false} onRestored={() => {}} onPromote={() => {}} />);
    fireEvent.click(within(await screen.findByTestId('version-row-2')).getByText('View'));
    const view = await screen.findByTestId('readonly-graph');
    expect(view.textContent).toContain('Nodes (2)');
    expect(screen.queryByRole('textbox')).toBeNull();
  });

  it('restore needs confirmation, warns about unsaved edits, then hands the NEW version to the page', async () => {
    const client = fakeVersions(versions);
    const onRestored = vi.fn();
    render(<AuthContextTestHarness session={null} permissions={[PERMISSIONS.workflowsAuthor]}><VersionHistoryPanel client={client} workflowId="wf" refreshKey={null} hasUnsavedChanges onRestored={onRestored} onPromote={() => {}} /></AuthContextTestHarness>);

    fireEvent.click(within(await screen.findByTestId('version-row-1')).getByText('Restore'));
    expect(client.restoreVersion).not.toHaveBeenCalled();
    expect(screen.getByText(/Unsaved edits in the editor will be replaced/)).toBeTruthy();

    fireEvent.click(screen.getByText('Confirm restore'));
    await waitFor(() => expect(onRestored).toHaveBeenCalledTimes(1));
    expect(client.restoreVersion).toHaveBeenCalledWith('wf', 'v-1');
    expect(onRestored.mock.calls[0][0].version.versionNumber).toBe(3);
  });
});

describe('VersionHistoryPanel permissions', () => {
  const versions = [v(2, { isHead: true }), v(1)];
  /** Renders the history for a user holding the given codes. */
  function renderFor(perms: string[]) {
    render(<AuthContextTestHarness session={null} permissions={perms}><VersionHistoryPanel client={fakeVersions(versions)} workflowId="wf" refreshKey={null} hasUnsavedChanges={false} onRestored={() => {}} onPromote={() => {}} /></AuthContextTestHarness>);
  }

  it('offers Restore only with the workflow-author permission and Promote only with the workflow-promote permission', async () => {
    renderFor([PERMISSIONS.workflowsView]);
    const row = await screen.findByTestId('version-row-1');
    expect(within(row).queryByText('Restore')).toBeNull();
    expect(within(row).queryByText(/Promote/)).toBeNull();
  });

  it('shows both actions when both codes are held', async () => {
    renderFor([PERMISSIONS.workflowsAuthor, PERMISSIONS.workflowsPromote]);
    const row = await screen.findByTestId('version-row-1');
    expect(within(row).getByText('Restore')).toBeTruthy();
    expect(within(row).getByText(/Promote/)).toBeTruthy();
  });
});

describe('PromotionPanel', () => {
  const versions = [v(2, { isHead: true }), v(1)];

  /**
   * Renders the panel with fakes and returns the promotion client so a test can assert on its calls.
   * @param promotion Overrides for the fake promotion client.
   * @param currentUserId The signed-in user id (default `user-9`, not the author).
   * @param overview Optional promotion overview override.
   * @param check Optional promotion check override.
   * @returns The fake promotion client.
   */
  function setup(promotion: Partial<IPromotionClient>, currentUserId = 'user-9', overview?: PromotionOverview, check?: PromotionCheck) {
    const promotionClient: IPromotionClient = {
      promote: vi.fn(async (): Promise<PromotionResult> => ({ kind: 'done' })),
      rollback: vi.fn(async (): Promise<PromotionResult> => ({ kind: 'done' })),
      ...promotion,
    };
    render(<PromotionPanel versionsClient={fakeVersions(versions, overview, check)} promotionClient={promotionClient} workflowId="wf" currentUserId={currentUserId} preselectedVersionId={null} refreshKey={null} />);
    return promotionClient;
  }

  it('shows the live version per environment and the history with who did it', async () => {
    setup({});
    const prod = await screen.findByTestId('env-Prod');
    expect(prod.textContent).toContain('Live: v1');
    expect(screen.getByTestId('env-Dev').textContent).toContain('Nothing live');
    expect(screen.getByRole('table', { name: 'Promotion history' }).textContent).toContain('Reviewer');
    // Named from the server's data, so Dev is absent because the server said so.
    const note = screen.getByTestId('maker-checker-note').textContent;
    expect(note).toContain('Staging or Prod');
    expect(note).not.toContain('Dev');
  });

  it('shows the credentials a version would be granted, and what blocks promoting it', async () => {
    setup({}, 'user-9', undefined, {
      credentialScopes: [{ targetType: 'HttpApi', scopeName: 'invoke' }],
      issues: [{ code: 'CYCLE_NO_EXIT', message: 'The loop through a, b has no way out.', nodeId: 'a' }],
    });
    const check = await screen.findByTestId('promotion-check');
    expect(check.textContent).toContain('HttpApi / invoke');
    expect(screen.getByTestId('promotion-blockers').textContent).toContain('The loop through a, b has no way out.');
    // Still clickable: the panel never predicts the server's answer by disabling the action.
    expect((screen.getByText('Promote v2 to Dev') as HTMLButtonElement).disabled).toBe(false);
  });

  it('shows the step and field of an AGENT_INPUT_MISMATCH blocker, and just the step when the server names no field', async () => {
    setup({}, 'user-9', undefined, {
      credentialScopes: [],
      issues: [
        { code: 'AGENT_INPUT_MISMATCH', message: 'Agent step "validate" does not supply required input "vendor".', nodeId: 'validate', field: 'vendor' },
        { code: 'AGENT_INPUT_MISMATCH', message: 'Agent step "other" binds a value of the wrong type.', nodeId: 'other' },
        { code: 'CYCLE_NO_EXIT', message: 'No way out.', nodeId: null },
      ],
    });
    const blockers = await screen.findByTestId('promotion-blockers');
    const where = within(blockers).getAllByTestId('promotion-issue-where');
    expect(where).toHaveLength(2);
    expect(where[0]).toHaveTextContent('(step validate, field vendor)');
    expect(where[1]).toHaveTextContent('(step other)');
    expect(blockers.querySelector('[data-issue-code="AGENT_INPUT_MISMATCH"]')).not.toBeNull();
    expect(blockers.textContent).toContain('does not supply required input "vendor"');
  });

  it('says plainly when a version needs no credentials, and shows no blockers when there are none', async () => {
    setup({});
    expect((await screen.findByTestId('promotion-check')).textContent).toContain('granted: none');
    expect(screen.queryByTestId('promotion-blockers')).toBeNull();
  });

  it('requires a second click, then promotes the selected (latest) version', async () => {
    const client = setup({});
    fireEvent.click(await screen.findByText('Promote v2 to Dev'));
    expect(client.promote).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText('Confirm promote'));
    await waitFor(() => expect(client.promote).toHaveBeenCalledWith('v-2', 'Dev'));
    expect((await screen.findByRole('alert')).textContent).toContain('v2 is now live in Dev');
  });

  it('shows a maker-checker refusal with the server message and does not hide or retry it', async () => {
    const client = setup({
      promote: vi.fn(async (): Promise<PromotionResult> => ({ kind: 'maker-checker-rejected', message: 'Approver must differ from author.' })),
    });
    fireEvent.click(await screen.findByText('Promote v2 to Staging'));
    fireEvent.click(screen.getByText('Confirm promote'));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('Refused by maker-checker: Approver must differ from author.');
    expect(client.promote).toHaveBeenCalledTimes(1);
  });

  it('warns only where the server says you cannot approve your own version, and still lets the server decide', async () => {
    setup({}, 'user-1');
    expect((await screen.findByTestId('env-Staging')).textContent).toContain('You authored this version');
    expect(screen.getByTestId('env-Prod').textContent).toContain('You authored this version');
    expect(screen.getByTestId('env-Dev').textContent).not.toContain('You authored this version');
    expect((screen.getByText('Promote v2 to Staging') as HTMLButtonElement).disabled).toBe(false);
  });

  it('follows the server when its configuration changes, naming nothing itself', async () => {
    const none = (environment: EnvironmentName, requiresSeparateApprover: boolean) => ({ environment, versionId: null, versionNumber: null, promotedAtUtc: null, requiresSeparateApprover });
    setup({}, 'user-1', { environments: [none('Dev', true), none('Staging', false), none('Prod', false)], history: [] });
    expect((await screen.findByTestId('env-Dev')).textContent).toContain('You authored this version');
    expect(screen.getByTestId('env-Staging').textContent).not.toContain('You authored this version');
    expect(screen.getByTestId('maker-checker-note').textContent).toContain('Promoting to Dev must');
  });

  it('rolls back with confirmation and only where something is live', async () => {
    const client = setup({});
    expect((await screen.findByText('Rollback Dev') as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(screen.getByText('Rollback Prod'));
    fireEvent.click(screen.getByText('Confirm rollback'));
    await waitFor(() => expect(client.rollback).toHaveBeenCalledWith('wf', 'Prod'));
  });

  it('styles the rollback confirm as the danger button', async () => {
    setup({});
    fireEvent.click(await screen.findByText('Rollback Prod'));
    expect(screen.getByText('Confirm rollback')).toHaveClass('btn-danger');
  });

  it('disables promoting a version to the environment it is already live in', async () => {
    setup({});
    fireEvent.change(await screen.findByLabelText('Version to promote'), { target: { value: 'v-1' } });
    expect((screen.getByText('Promote v1 to Prod') as HTMLButtonElement).disabled).toBe(true);
  });
});
