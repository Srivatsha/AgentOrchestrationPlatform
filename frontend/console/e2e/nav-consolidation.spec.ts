/**
 * File: nav-consolidation.spec.ts
 * Browser test of the consolidated navigation (build-console-nav-consolidation) against the REAL stack (no mocked network): sign in
 * as an Admin, see that the left nav has no Queues or Assets entries, open Runs and switch between its Runs and Queues tabs (the tab
 * is held in the address), and open the Projects page's "Shared" entry, whose Queues tab links back to Runs > Queues filtered to shared.
 *
 * It needs the real stack up (Gateway, Registry, Queues and Assets services, SQL Server). Set `E2E_REAL_STACK=1` to run it; otherwise
 * it is skipped (never faked). The session lives in memory only, so every navigation after sign-in is a click inside the app.
 */
import { test, expect } from '@playwright/test';

test.skip(!process.env.E2E_REAL_STACK, 'Needs the real stack: set E2E_REAL_STACK=1.');

test('nav has no Queues/Assets; Runs has Runs and Queues tabs; Projects has a Shared entry', async ({ browser }) => {
  test.setTimeout(90_000);
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();

  await page.goto('/login');
  await page.selectOption('#role', 'Admin');
  await page.click('button[type=submit]');

  const nav = page.getByRole('navigation', { name: 'Primary' });
  await expect(nav.getByRole('link', { name: 'Runs' })).toBeVisible({ timeout: 30_000 });
  await expect(nav.getByRole('link', { name: 'Queues' })).toHaveCount(0);
  await expect(nav.getByRole('link', { name: 'Assets' })).toHaveCount(0);

  // Runs > Queues tab.
  await nav.getByRole('link', { name: 'Runs' }).click();
  await expect(page.getByRole('tab', { name: 'Runs' })).toHaveAttribute('aria-selected', 'true');
  await page.getByRole('tab', { name: 'Queues' }).click();
  await expect(page).toHaveURL(/tab=queues/);
  await expect(page.getByRole('heading', { name: 'Queues' })).toBeVisible();

  // Projects > Shared.
  await nav.getByRole('link', { name: 'Projects' }).click();
  await page.getByRole('link', { name: 'Shared', exact: true }).click();
  await expect(page).toHaveURL(/\/projects\/shared/);
  await expect(page.getByRole('heading', { name: 'Assets' })).toBeVisible();
  await page.getByRole('tab', { name: 'Queues' }).click();
  await page.getByRole('link', { name: 'Open shared queues' }).click();
  await expect(page).toHaveURL(/tab=queues&shared=1/);
  await expect(page.getByRole('status')).toContainText('shared queues');
});
