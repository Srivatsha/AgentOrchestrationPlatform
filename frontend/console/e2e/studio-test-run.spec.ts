/**
 * File: studio-test-run.spec.ts
 * Browser test of Studio's Test run dialog against REAL services (no mocked network): sign in with the
 * Gateway's dev token issuer, open a workflow in Studio, and press Test run.
 *
 * - If nothing is promoted to Dev yet, the dialog says so and opens the release page's Promotions tab;
 *   the test promotes the latest version there and returns to Studio.
 * - It then edits the canvas (renames the first node), presses Test run, sees the unsaved-edits
 *   warning, proves invalid JSON is refused, runs with a custom JSON input ("Run the promoted version
 *   anyway"), and lands on the run in Runs showing exactly that input. The run is then cancelled.
 *
 * Needs the real stack (Gateway, Agent Runner worker, Workflow Registry, SQL Server) and one workflow
 * whose first step is a long wait and which has a saved version that passes the promotion check. Set
 * `E2E_REAL_STACK=1`, `E2E_WORKFLOW_ID` and `E2E_WORKFLOW_NAME` to run it; otherwise it is skipped.
 */
import { test, expect } from '@playwright/test';

const WORKFLOW_ID = process.env.E2E_WORKFLOW_ID ?? '';
const WORKFLOW_NAME = process.env.E2E_WORKFLOW_NAME ?? '';

test.skip(!process.env.E2E_REAL_STACK || !WORKFLOW_ID || !WORKFLOW_NAME, 'Needs the real stack: set E2E_REAL_STACK=1, E2E_WORKFLOW_ID and E2E_WORKFLOW_NAME.');

test('Studio Test run: warning for canvas edits, JSON input validated, run lands in Runs showing the input', async ({ browser }) => {
  test.setTimeout(150_000);
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();

  await page.goto('/login');
  await page.selectOption('#role', 'Admin');
  await page.click('button[type=submit]');

  // Open the workflow in Studio from its Environments row (the session is in memory, so no reloads).
  await expect(page.locator('nav a[href="/release/environments"]')).toBeVisible({ timeout: 30_000 });
  /** Opens the workflow in Studio from Release > Environments and waits for its draft to load. */
  async function openInStudio(): Promise<void> {
    await page.click('nav a[href="/release/environments"]');
    await expect(page.getByRole('heading', { name: 'Environments' })).toBeVisible();
    const row = page.getByRole('row').filter({ has: page.getByRole('link', { name: WORKFLOW_NAME, exact: true }) });
    const headLoaded = page.waitForResponse((r) => r.url().includes(`/workflows/${WORKFLOW_ID}/versions/head`), { timeout: 30_000 });
    await row.getByRole('link', { name: 'Open in Studio' }).click();
    await headLoaded;
    await expect(page.getByText('Loading workflow…')).toHaveCount(0);
    await expect(page.getByTestId('test-run-button')).toBeEnabled({ timeout: 30_000 });
  }
  await openInStudio();

  // Nothing promoted yet? The dialog offers the release page instead of an error; promote there.
  await page.getByTestId('test-run-button').click();
  const dialog = page.getByTestId('test-run-dialog');
  await expect(dialog).toBeVisible();
  const nothing = dialog.getByTestId('test-run-nothing-promoted');
  const input = dialog.getByTestId('test-run-input');
  await expect(nothing.or(input)).toBeVisible({ timeout: 30_000 });
  if (await nothing.isVisible()) {
    await dialog.getByTestId('test-run-open-release').click();
    await page.waitForURL(new RegExp(`/release/workflows/${WORKFLOW_ID}\\?tab=promotions`));
    const promote = page.getByRole('button', { name: /^Promote v\d+ to Dev$/ });
    await expect(promote).toBeVisible({ timeout: 30_000 });
    await promote.click();
    await page.getByRole('button', { name: 'Confirm promote' }).click();
    await expect(page.getByRole('alert').filter({ hasText: /is now live in Dev/ })).toBeVisible({ timeout: 30_000 });
    await openInStudio();
  } else {
    await page.keyboard.press('Escape');
  }

  // Edit the canvas: rename the first node. Nothing is saved to the promoted version.
  await page.getByTestId('graph-canvas').getByText(/^Wait/).first().click();
  await page.locator('#displayName').fill(`Wait edited ${Date.now()}`);

  // Test run now warns that the canvas differs from the promoted version.
  await page.getByTestId('test-run-button').click();
  await expect(page.getByTestId('test-run-unsaved-warning')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('test-run-promote')).toBeVisible();

  // Invalid JSON is refused with a message and nothing is sent.
  const typed = page.getByTestId('test-run-input');
  await typed.fill('{"orderId": ');
  await page.getByTestId('test-run-confirm').click();
  await expect(page.getByTestId('test-run-input-error')).toContainText('Not valid JSON');
  await expect(page).toHaveURL(/workflow-studio/);

  // A custom input runs the promoted version anyway and lands on the run, showing that input.
  const marker = `polish-${Date.now()}`;
  await typed.fill(`{"marker":"${marker}","orderId":42}`);
  await page.getByRole('button', { name: 'Run the promoted version anyway' }).click();
  await page.waitForURL(/\/runs\/[0-9a-f-]{36}/, { timeout: 30_000 });
  await expect(page.getByTestId('run-input')).toContainText(marker, { timeout: 30_000 });
  await expect(page.getByTestId('run-input')).toContainText('"orderId":42');

  // Cancel the run so it does not linger.
  const cancel = page.getByTestId('run-cancel');
  if (await cancel.isVisible({ timeout: 45_000 }).catch(() => false)) {
    await cancel.click();
    await page.getByTestId('confirm-cancel').click();
  }

  await context.close();
});
