/**
 * File: approvalStack.ts
 * Shared helpers for the approval inbox browser tests, which run against the REAL stack (no mocked
 * network): sign in as a given user through the Gateway's dev token issuer, start a run of a promoted
 * workflow whose first step is an `approval.human` node, and wait until it is paused on its approval.
 *
 * Environment (all optional except the first two, which also gate the tests):
 * - `E2E_REAL_STACK=1`           the real stack is up (Gateway, Approvals API, Runner worker, Registry, SQL Server).
 * - `E2E_APPROVAL_WORKFLOW_NAME` exact name of a promoted workflow: approval.human (assignee `role:Approver`),
 *                                then a decision on the outcome, then a terminal. The workflow is created by
 *                                whoever starts the stack; nothing about it is committed.
 * - `E2E_APPROVER_USER_ID`       a second user holding the Approver role (default the seeded-by-test-setup
 *                                44444444-4444-4444-4444-444444444444), for the two-session race.
 */
import { expect, type Browser, type BrowserContext, type Page } from '@playwright/test';

/** The exact name of the promoted approval workflow, or '' when not configured. */
export const APPROVAL_WORKFLOW_NAME = process.env.E2E_APPROVAL_WORKFLOW_NAME ?? '';
/** A second Approver-role user's id, for the race test. */
export const APPROVER_USER_ID = process.env.E2E_APPROVER_USER_ID ?? '44444444-4444-4444-4444-444444444444';
/** True when the tests should run: the real stack is up and the workflow is named. */
export const STACK_READY = Boolean(process.env.E2E_REAL_STACK && APPROVAL_WORKFLOW_NAME);
/** The skip message shown when the real stack is not configured. */
export const SKIP_REASON = 'Needs the real stack: set E2E_REAL_STACK=1 and E2E_APPROVAL_WORKFLOW_NAME.';

/**
 * Opens a fresh browser context (service workers blocked so no mock layer can claim a route) and signs in.
 * @param browser The Playwright browser.
 * @param role The role to sign in with.
 * @param userId The user id to sign in as; omitted keeps the login form's default (the seeded dev user).
 * @returns The context and its page, landed after sign-in.
 */
export async function signIn(browser: Browser, role: 'Admin' | 'Approver' | 'Operator' | 'Viewer', userId?: string): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();
  await page.goto('/login');
  if (userId) {
    await page.fill('#userId', userId);
  }
  // The sign-in form no longer has a role picker (personas come from the database), so choose a role only when one is offered.
  if ((await page.locator('#role').count()) > 0) {
    await page.selectOption('#role', role);
  }
  await page.click('button[type=submit]');
  await expect(page.locator('nav').getByText('Execution', { exact: true })).toBeVisible();
  return { context, page };
}

/**
 * Starts a run of the approval workflow from the Runs page and waits until it is paused on its approval.
 * @param page A signed-in page (a role that may start runs and read approvals, such as Admin).
 * @returns The new run's id.
 * @remarks
 * Steps:
 * 1. Runs, Start run, pick the workflow by name, confirm.
 * 2. The run detail opens; creating the approval task takes a few seconds, so wait for the waiting banner.
 */
export async function startPausedRun(page: Page): Promise<string> {
  await page.click('nav a[href="/runs"]');
  await expect(page.getByRole('heading', { name: 'Runs' })).toBeVisible();
  await page.getByRole('button', { name: 'Start run' }).click();
  await page.selectOption('#start-run-workflow', { label: APPROVAL_WORKFLOW_NAME });
  await expect(page.getByTestId('start-run-target')).toBeVisible();
  await page.getByRole('dialog').getByRole('button', { name: 'Start run' }).click();
  await page.waitForURL(/\/runs\/[0-9a-f-]{36}/);
  const runId = page.url().match(/\/runs\/([0-9a-f-]{36})/)![1];
  await expect(page.getByTestId('run-waiting-approval')).toBeVisible({ timeout: 90_000 });
  return runId;
}

/**
 * Opens the approvals inbox from the nav and returns the row for one run.
 * @param page A signed-in page whose role may use approvals.
 * @param runId The run whose pending task to find.
 * @returns A locator for that run's pending row (waited for).
 */
export async function pendingRowFor(page: Page, runId: string) {
  await page.click('nav a[href="/approvals"]');
  await expect(page.getByRole('heading', { name: 'Approval inbox' })).toBeVisible();
  const row = page.locator('tr', { has: page.locator(`a[aria-label="Open run ${runId}"]`) });
  await expect(row).toBeVisible({ timeout: 30_000 });
  return row;
}
