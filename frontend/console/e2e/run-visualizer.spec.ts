/**
 * File: run-visualizer.spec.ts
 * The run visualizer's browser test against REAL services (no mocked network). A real run of a promoted
 * approval workflow is started from the Runs page. The test watches the approval node on the read-only
 * graph change from running to waiting for approval, opens the step details drawer on every step, approves
 * the task from the inbox, and watches the node become done and the run complete. It then promotes a second
 * version of the workflow and opens the run again, which must still draw the first version's graph. Screenshots of
 * each stage go to `E2E_SHOT_DIR` when it is set.
 *
 * Needs the real stack (Gateway, Registry, Approvals API, Runner worker, SQL Server) and the approval workflow
 * of `approvalStack.ts` (a single `approval.human` node "review" then a terminal "done"). Extra environment:
 * - `E2E_REGISTRY_URL`  the Platform API's base URL, used to save and promote version 2 (default http://localhost:5000; the Registry routes are served by the one API);
 * - `E2E_SHOT_DIR`      a directory for screenshots (optional).
 * Otherwise the test is skipped (it is never faked).
 */
import { test, expect, type Page } from '@playwright/test';
import { SKIP_REASON, STACK_READY, APPROVAL_WORKFLOW_NAME, pendingRowFor, signIn } from './approvalStack';

test.skip(!STACK_READY, SKIP_REASON);

const REGISTRY = process.env.E2E_REGISTRY_URL ?? 'http://localhost:5000';
const SHOT_DIR = process.env.E2E_SHOT_DIR;

/** Saves a screenshot of the page when a directory is configured. */
async function shot(page: Page, name: string): Promise<void> {
  if (!SHOT_DIR) return;
  await page.waitForTimeout(700); // let the node entrance animation finish
  await page.screenshot({ path: `${SHOT_DIR}/${name}.png`, fullPage: false });
}

/** Opens a run from the Runs list by client-side navigation (a full page load would drop the in-memory session). */
async function openRun(page: Page, runId: string): Promise<void> {
  await page.click('nav a[href="/runs"]');
  await page.locator(`a[href="/runs/${runId}"]`).first().click();
  await page.waitForURL(new RegExp(`/runs/${runId}`));
}

test('a real approval run is drawn on its graph: running, waiting, done, with step details and a pinned version', async ({ browser }) => {
  test.setTimeout(240_000);
  const { context, page } = await signIn(browser, 'Admin');

  // Start the run from the Runs page; the run detail opens.
  await page.click('nav a[href="/runs"]');
  await page.getByRole('button', { name: 'Start run' }).click();
  await page.selectOption('#start-run-workflow', { label: APPROVAL_WORKFLOW_NAME });
  await page.getByRole('dialog').getByRole('button', { name: 'Start run' }).click();
  await page.waitForURL(/\/runs\/[0-9a-f-]{36}/);
  const runId = page.url().match(/\/runs\/([0-9a-f-]{36})/)![1];

  // The graph of the pinned version is drawn read-only, with the legend.
  await expect(page.getByTestId('node-review')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByRole('img', { name: 'Run graph canvas (read-only)' })).toBeVisible();
  await expect(page.getByTestId('node-port-review')).toHaveCount(0);
  await expect(page.getByTestId('run-graph-legend')).toBeVisible();
  await expect(page.getByTestId('run-graph-caption')).toContainText('Version v1');
  await shot(page, '1-started');

  // running, then waiting for approval, on the real overlay.
  const reviewBadge = page.getByTestId('node-run-review');
  await expect(reviewBadge).toHaveAttribute('data-run-visual', /^(running|waiting-approval)$/, { timeout: 60_000 });
  const sawRunning = (await reviewBadge.getAttribute('data-run-visual')) === 'running';
  if (sawRunning) await shot(page, '2-running');
  await expect(reviewBadge).toHaveAttribute('data-run-visual', 'waiting-approval', { timeout: 90_000 });
  await expect(page.getByTestId('run-waiting-approval')).toBeVisible();
  await expect(page.getByTestId('node-run-done')).toHaveAttribute('data-run-visual', 'not-reached');
  await shot(page, '3-waiting');

  // Step details for the waiting step, reached from the graph, and linked selection into the timeline.
  await page.getByTestId('node-review').click();
  await expect(page).toHaveURL(/step=review/);
  const drawer = page.getByTestId('run-step-drawer');
  await expect(drawer).toBeVisible();
  await expect(drawer.getByTestId('drawer-title')).toHaveText('Manager review');
  await expect(drawer.getByTestId('drawer-status')).toContainText('Waiting for approval');
  await expect(drawer.getByTestId('drawer-approval')).toContainText('Role Approver', { timeout: 15_000 });
  await expect(drawer.getByTestId('drawer-decision')).toContainText('Waiting for a decision');
  await expect(page.getByTestId('run-step-review')).toHaveAttribute('data-selected', 'true');
  await shot(page, '4-waiting-details');
  await drawer.getByRole('button', { name: 'Close step details' }).click();

  // Approve from the inbox, then come back to the run.
  const row = await pendingRowFor(page, runId);
  await row.getByRole('button', { name: /^Review approval/ }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel(/Comment/).fill('Checked against the claim');
  await dialog.getByRole('button', { name: 'Submit decision' }).click();
  await expect(dialog.getByText('Decision recorded.')).toBeVisible({ timeout: 30_000 });
  await dialog.getByRole('button', { name: 'Close' }).click();
  await openRun(page, runId);

  // The node becomes done and the run completes; the taken edge is highlighted.
  await expect(page.getByText('Completed', { exact: true }).first()).toBeVisible({ timeout: 120_000 });
  await expect(page.getByTestId('node-run-review')).toHaveAttribute('data-run-visual', 'done');
  await expect(page.getByTestId('edge-e1')).toHaveAttribute('data-run-edge', 'taken');
  await shot(page, '5-done');

  // Step details for every step: open from the toolbar, then walk with Next and the arrow keys.
  await page.getByTestId('run-step-details').click();
  const finalDrawer = page.getByTestId('run-step-drawer');
  await expect(finalDrawer).toBeVisible();
  const total = Number((await finalDrawer.getByTestId('drawer-position').innerText()).match(/of (\d+)/)![1]);
  expect(total).toBeGreaterThanOrEqual(1);
  const titles: string[] = [await finalDrawer.getByTestId('drawer-title').innerText()];
  await expect(finalDrawer.getByTestId('drawer-decision')).toContainText('Approved', { timeout: 15_000 });
  await expect(finalDrawer.getByTestId('drawer-approval')).toContainText('Checked against the claim');
  await shot(page, '6-done-details-1');
  for (let i = 1; i < total; i++) {
    await finalDrawer.focus();
    await page.keyboard.press('ArrowRight');
    await expect(finalDrawer.getByTestId('drawer-position')).toContainText(`Step ${i + 1} of ${total}`);
    titles.push(await finalDrawer.getByTestId('drawer-title').innerText());
    await shot(page, `7-done-details-${i + 1}`);
  }
  expect(new Set(titles).size).toBe(total);
  await page.keyboard.press('Escape');
  await expect(finalDrawer).toHaveCount(0);

  // Version pinning: promote version 2 (an extra node), open the run again, and it still draws version 1.
  const token = (await (await page.request.post('/api/v1/dev-auth/token', { data: { userId: '22222222-2222-2222-2222-222222222222', tenantId: '11111111-1111-1111-1111-111111111111' } })).json()).accessToken as string;
  const headers = { authorization: `Bearer ${token}` };
  const workflows = (await (await page.request.get(`${REGISTRY}/api/v1/workflows`, { headers })).json()) as { workflowId: string; name: string }[];
  const workflowId = workflows.find((w) => w.name === APPROVAL_WORKFLOW_NAME)!.workflowId;
  const v2 = await page.request.post(`${REGISTRY}/api/v1/workflows/${workflowId}/versions/draft`, {
    headers,
    data: {
      authorId: '22222222-2222-2222-2222-222222222222',
      startNodeId: 'review',
      nodes: [
        { nodeId: 'review', nodeType: 'approval.human', displayName: 'Manager review', properties: { AssigneeRule: 'role:Approver', SlaWindowMinutes: '60' } },
        { nodeId: 'audit', nodeType: 'terminal', displayName: 'Audit trail', properties: { Outcome: 'Succeeded' } },
        { nodeId: 'done', nodeType: 'terminal', displayName: 'Approved', properties: { Outcome: 'Succeeded' } },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'review', toNodeId: 'done', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'review', toNodeId: 'audit', conditionType: 'OnFailure' },
      ],
    },
  });
  expect(v2.ok()).toBeTruthy();
  const v2Id = ((await v2.json()) as { workflowVersionId: string }).workflowVersionId;
  const promoted = await page.request.post(`${REGISTRY}/api/v1/workflows/versions/${v2Id}/promote`, { headers, data: { environment: 'Dev' } });
  expect(promoted.ok()).toBeTruthy();

  await openRun(page, runId);
  await expect(page.getByTestId('node-review')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('node-audit')).toHaveCount(0);
  await expect(page.getByTestId('run-graph-caption')).toContainText('Version v1');
  await shot(page, '8-still-v1-after-v2');

  await context.close();
});
