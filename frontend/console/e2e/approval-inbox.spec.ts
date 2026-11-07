/**
 * File: approval-inbox.spec.ts
 * The approval inbox against the REAL stack (no mocked network). A real run is started and pauses on its
 * approval; the run page names the real assignee and step; the inbox row and decision dialog show the
 * real context; then one run is APPROVED (and completes) and another REJECTED (and ends Cancelled, the
 * owner's section 23 default), each appearing in the Resolved view with decision, resolver and comment.
 * A Viewer never sees the Approvals link.
 *
 * Needs the real stack and the approval workflow described in `approvalStack.ts`; otherwise skipped
 * (never faked).
 */
import { test, expect } from '@playwright/test';
import { SKIP_REASON, STACK_READY, pendingRowFor, signIn, startPausedRun } from './approvalStack';

test.skip(!STACK_READY, SKIP_REASON);

test('a real paused run is approved from the inbox and completes', async ({ browser }) => {
  test.setTimeout(180_000);
  const { context, page } = await signIn(browser, 'Admin');
  const runId = await startPausedRun(page);

  // The run page says who it waits on and where, with the SLA, from the real task.
  const banner = page.getByTestId('run-waiting-approval');
  await expect(banner).toContainText('role Approver');
  await expect(banner).toContainText('Manager approval');
  await expect(banner).toContainText(/SLA due in/);

  // The inbox row and the dialog carry the real context.
  await page.getByRole('link', { name: 'Open the approvals inbox' }).click();
  const row = await pendingRowFor(page, runId);
  await expect(row).toContainText('Manager approval');
  await expect(row).toContainText('role Approver');
  await expect(row).toContainText(/due in/);
  await row.getByRole('button', { name: /^Review approval/ }).click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByTestId('approval-run-input')).toBeVisible();
  await expect(dialog.getByRole('link', { name: runId })).toBeVisible();

  await dialog.getByRole('button', { name: 'Submit decision' }).click();
  await expect(dialog.getByText('Decision recorded.')).toBeVisible({ timeout: 30_000 });
  await dialog.getByRole('button', { name: 'Close' }).click();

  // The task leaves Pending and appears in Resolved with decision, resolver and time.
  await expect(page.locator('tr', { has: page.locator(`a[aria-label="Open run ${runId}"]`) })).toHaveCount(0, { timeout: 30_000 });
  await page.getByRole('tab', { name: 'Resolved' }).click();
  const resolved = page.locator('tr', { has: page.locator(`a[aria-label="Open run ${runId}"]`) });
  await expect(resolved).toHaveCount(1, { timeout: 30_000 });
  await expect(resolved).toContainText('Approved');
  await expect(resolved).toContainText('Dev User');

  // The run resumes and completes.
  await resolved.getByRole('link', { name: `Open run ${runId}` }).click();
  await expect(page.getByText('Completed', { exact: true }).first()).toBeVisible({ timeout: 90_000 });
  await expect(page.getByTestId('run-waiting-approval')).toHaveCount(0);

  await context.close();
});

test('a real paused run is rejected with a comment and ends Cancelled', async ({ browser }) => {
  test.setTimeout(180_000);
  const { context, page } = await signIn(browser, 'Admin');
  const runId = await startPausedRun(page);

  const row = await pendingRowFor(page, runId);
  await row.getByRole('button', { name: /^Review approval/ }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Reject').check();
  await expect(dialog.getByText('Rejecting ends the run as Cancelled.')).toBeVisible();
  // A comment is required: submit stays disabled until one is written.
  await expect(dialog.getByRole('button', { name: 'Submit decision' })).toBeDisabled();
  await dialog.getByLabel(/Comment/).fill('Amount does not match the claim');
  await dialog.getByRole('button', { name: 'Submit decision' }).click();
  await expect(dialog.getByText('Decision recorded.')).toBeVisible({ timeout: 30_000 });
  await dialog.getByRole('button', { name: 'Close' }).click();

  await page.getByRole('tab', { name: 'Resolved' }).click();
  const resolved = page.locator('tr', { has: page.locator(`a[aria-label="Open run ${runId}"]`) });
  await expect(resolved).toHaveCount(1, { timeout: 30_000 });
  await expect(resolved).toContainText('Rejected');
  await expect(resolved).toContainText('Dev User');
  await expect(resolved).toContainText('Amount does not match the claim');

  await resolved.getByRole('link', { name: `Open run ${runId}` }).click();
  await expect(page.getByText('Cancelled', { exact: true }).first()).toBeVisible({ timeout: 90_000 });

  await context.close();
});

test('a Viewer is not shown the Approvals link', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'Viewer');
  await expect(page.locator('nav a[href="/runs"]')).toBeVisible();
  await expect(page.locator('nav a[href="/approvals"]')).toHaveCount(0);
  await context.close();
});
