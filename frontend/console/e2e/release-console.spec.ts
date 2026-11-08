/**
 * File: release-console.spec.ts
 * The Release console's browser test against REAL services (no mocked network): sign in with the
 * Gateway's dev token issuer, open a workflow in Studio, choose "Promote...", promote its latest
 * version to Dev on the workflow's release page, see Release > Environments show it live in Dev, go
 * back to Studio from the row's link, press Test run, and land on the new run in Runs.
 *
 * It needs the real stack up (Gateway, Agent Runner worker, Workflow Registry, SQL Server) and one
 * workflow with a saved version that passes the promotion check. Set `E2E_REAL_STACK=1`,
 * `E2E_WORKFLOW_ID` and `E2E_WORKFLOW_NAME` (its exact name) to run it; otherwise the test is skipped
 * (it is never faked). The test always saves a NEW version first and then promotes it, so a promotion
 * really happens on every run (it fails if the promote button is not offered). Ports and the database are chosen by whoever starts the stack, through environment
 * variables only: nothing about them is committed.
 */
import { test, expect } from '@playwright/test';

const WORKFLOW_ID = process.env.E2E_WORKFLOW_ID ?? '';
const WORKFLOW_NAME = process.env.E2E_WORKFLOW_NAME ?? '';

test.skip(!process.env.E2E_REAL_STACK || !WORKFLOW_ID || !WORKFLOW_NAME, 'Needs the real stack: set E2E_REAL_STACK=1, E2E_WORKFLOW_ID and E2E_WORKFLOW_NAME.');

test('Studio -> Promote... -> promote to Dev -> Environments shows it -> Test run lands on the run', async ({ browser }) => {
  test.setTimeout(120_000);
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();

  await page.goto('/login');
  await page.selectOption('#role', 'Admin');
  await page.click('button[type=submit]');

  // The session lives in memory only, so every navigation after sign-in happens inside the app (a
  // full page load would sign the user out). Open the workflow in Studio from its Environments row.
  await expect(page.locator('nav a[href="/release/environments"]')).toBeVisible({ timeout: 30_000 });
  await page.click('nav a[href="/release/environments"]');
  await expect(page.getByRole('heading', { name: 'Environments' })).toBeVisible();
  const firstRow = page.getByRole('row').filter({ has: page.getByRole('link', { name: WORKFLOW_NAME, exact: true }) });
  const headLoaded = page.waitForResponse((r) => r.url().includes(`/workflows/${WORKFLOW_ID}/versions/head`), { timeout: 30_000 });
  await firstRow.getByRole('link', { name: 'Open in Studio' }).click();
  await headLoaded;
  await expect(page.getByText('Loading workflow…')).toHaveCount(0);

  // Studio: the reduced toolbar offers Test run and Promote...; the moved drawers are gone.
  await expect(page.getByTestId('promote-button')).toBeEnabled({ timeout: 30_000 });
  await expect(page.getByTestId('test-run-button')).toBeVisible();
  await expect(page.getByTestId('versions-button')).toHaveCount(0);
  await expect(page.getByTestId('triggers-button')).toHaveCount(0);

  // Save a NEW version so there is always something un-promoted to promote (a latest version that is
  // already live in Dev would otherwise make the promote step a no-op and the test vacuous).
  // The Registry returns the existing head when the graph is unchanged, so the saved graph must
  // differ: rename the first node to a unique name.
  await page.getByTestId('graph-canvas').getByText(/^Wait/).first().click();
  await page.locator('#displayName').fill(`Wait ${Date.now()}`);
  await expect(page.getByTestId('publish-button')).toBeEnabled({ timeout: 30_000 });
  await page.getByTestId('publish-button').click();
  await expect(page.getByText('Version saved.')).toBeVisible({ timeout: 30_000 });

  // Promote...: opens the workflow's release page on the Promotions tab.
  await page.getByTestId('promote-button').click();
  await page.waitForURL(new RegExp(`/release/workflows/${WORKFLOW_ID}\\?tab=promotions`));
  await expect(page.getByRole('heading', { name: WORKFLOW_NAME })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Promotions' })).toHaveAttribute('aria-selected', 'true');

  // Promote the selected (latest) version to Dev. It must be offered: the version was just saved.
  const promote = page.getByRole('button', { name: /^Promote v\d+ to Dev$/ });
  await expect(promote).toBeVisible({ timeout: 30_000 });
  await expect(promote).toBeEnabled();
  const promotedVersion = (await promote.innerText()).match(/v(\d+)/)![1];
  await promote.click();
  await page.getByRole('button', { name: 'Confirm promote' }).click();
  await expect(page.getByRole('alert').filter({ hasText: /is now live in Dev/ })).toBeVisible({ timeout: 30_000 });

  // Release > Environments: the workflow's Dev cell shows exactly the version just promoted.
  await page.click('nav a[href="/release/environments"]');
  await expect(page.getByRole('heading', { name: 'Environments' })).toBeVisible();
  const row = page.getByRole('row').filter({ has: page.getByRole('link', { name: WORKFLOW_NAME, exact: true }) });
  await expect(row.getByTestId('cell-Dev').locator('span.font-medium')).toHaveText(`v${promotedVersion}`, { timeout: 30_000 });

  // Back to Studio for the draft (deep link), then Test run lands on the run in Runs.
  await row.getByRole('link', { name: 'Open in Studio' }).click();
  await expect(page.getByTestId('test-run-button')).toBeEnabled({ timeout: 30_000 });
  await page.getByTestId('test-run-button').click();
  await page.getByTestId('test-run-confirm').click();
  await page.waitForURL(/\/runs\/[0-9a-f-]{36}/, { timeout: 30_000 });
  await expect(page.getByRole('heading', { name: new RegExp(WORKFLOW_NAME) })).toBeVisible();

  // Cancel the run so it does not linger.
  const cancel = page.getByTestId('run-cancel');
  if (await cancel.isVisible({ timeout: 45_000 }).catch(() => false)) {
    await cancel.click();
    await page.getByTestId('confirm-cancel').click();
  }

  await context.close();
});
