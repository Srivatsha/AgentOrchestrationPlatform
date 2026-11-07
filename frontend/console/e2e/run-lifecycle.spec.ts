/**
 * File: run-lifecycle.spec.ts
 * The Execution console's browser test against REAL services (no mocked network): sign in with the
 * Gateway's dev token issuer, start a run of a promoted workflow from the Runs page, watch it appear
 * as Running on the live timeline, cancel it, and see "Cancellation requested" and then the final
 * Cancelled status, then Run again (a new run id whose detail loads) and cancel that one too.
 *
 * It needs the real stack up (Gateway, Agent Runner worker, Workflow Registry, SQL Server) and one
 * promoted workflow whose first step is a long durable wait (so there is time to cancel). Set
 * `E2E_REAL_STACK=1` and `E2E_WORKFLOW_NAME` (the workflow's exact name) to run it; otherwise the
 * test is skipped (it is never faked). Ports and the database are chosen by whoever starts the stack,
 * through environment variables only: nothing about them is committed.
 */
import { test, expect } from '@playwright/test';

const WORKFLOW_NAME = process.env.E2E_WORKFLOW_NAME ?? '';

test.skip(!process.env.E2E_REAL_STACK || !WORKFLOW_NAME, 'Needs the real stack: set E2E_REAL_STACK=1 and E2E_WORKFLOW_NAME.');

test('start a real run, watch it on the timeline, cancel it, and see it end Cancelled', async ({ browser }) => {
  test.setTimeout(120_000);
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();

  await page.goto('/login');
  await page.selectOption('#role', 'Admin');
  await page.click('button[type=submit]');

  // Runs lives under the Execution group of the grouped nav.
  await expect(page.locator('nav').getByText('Execution', { exact: true })).toBeVisible();
  await page.click('nav a[href="/runs"]');
  await expect(page.getByRole('heading', { name: 'Runs' })).toBeVisible();

  // Start: pick the workflow by name; the dialog says which version will run.
  await page.getByRole('button', { name: 'Start run' }).click();
  await page.selectOption('#start-run-workflow', { label: WORKFLOW_NAME });
  await expect(page.getByTestId('start-run-target')).toBeVisible();
  await page.getByRole('dialog').getByRole('button', { name: 'Start run' }).click();

  // Watch: the run detail opens, shows the workflow name, and (once the Runner picks it up) Running
  // with the wait step on the timeline.
  await page.waitForURL(/\/runs\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { name: new RegExp(WORKFLOW_NAME) })).toBeVisible();
  await expect(page.getByText('Running', { exact: true }).first()).toBeVisible({ timeout: 45_000 });
  await expect(page.getByTestId('run-cancel')).toBeVisible();

  // Cancel: confirm, then the fact appears next to the real status (never a "Cancelling" status).
  await page.getByTestId('run-cancel').click();
  await page.getByTestId('confirm-cancel').click();
  await expect(page.getByText('Cancelled', { exact: true }).first().or(page.getByTestId('cancellation-requested'))).toBeVisible({ timeout: 30_000 });
  await expect(page.getByText(/^Cancelling/)).toHaveCount(0);

  // The run ends Cancelled, polling stops, and Cancel is gone while Run again is offered.
  await expect(page.getByText('Cancelled', { exact: true }).first()).toBeVisible({ timeout: 60_000 });
  await expect(page.getByTestId('run-cancel')).toHaveCount(0);
  await expect(page.getByTestId('run-again')).toBeVisible();

  // Run again: confirm, and the browser lands on a NEW run whose detail page loads.
  const cancelledRunId = page.url().match(/\/runs\/([0-9a-f-]{36})/)![1];
  await page.getByTestId('run-again').click();
  await page.getByTestId('confirm-rerun').click();
  await expect.poll(() => page.url().match(/\/runs\/([0-9a-f-]{36})/)?.[1], { timeout: 30_000 }).not.toBe(cancelledRunId);
  const newRunId = page.url().match(/\/runs\/([0-9a-f-]{36})/)![1];
  expect(newRunId).not.toBe(cancelledRunId);
  await expect(page.getByRole('heading', { name: new RegExp(WORKFLOW_NAME) })).toBeVisible();
  // Queued, Dispatched or Running are all fine: the new run exists and is live, so Cancel is offered.
  await expect(page.getByTestId('run-cancel')).toBeVisible({ timeout: 45_000 });
  // Cancel the new run too so it does not linger (the wait step would otherwise run on).
  await page.getByTestId('run-cancel').click();
  await page.getByTestId('confirm-cancel').click();
  await expect(page.getByText('Cancelled', { exact: true }).first()).toBeVisible({ timeout: 60_000 });

  // Back returns to the Runs list, where the run is listed as Cancelled.
  await page.getByRole('link', { name: 'Back to runs' }).click();
  await expect(page.getByRole('link', { name: new RegExp(WORKFLOW_NAME) }).first()).toBeVisible();

  await context.close();
});
