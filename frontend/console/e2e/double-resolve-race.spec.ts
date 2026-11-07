/**
 * File: double-resolve-race.spec.ts
 * The approval inbox's race test against the REAL stack (no mocked network): a real run pauses on a
 * real approval task, and two independent browser sessions (the dev Admin and a second user holding
 * the Approver role) open the same task, then both submit. Exactly one decision is recorded; the other
 * session is told "already resolved by someone else" (never a generic failure), and the Resolved view
 * lists the task exactly once with the winner's decision.
 *
 * Needs the real stack and the approval workflow described in `approvalStack.ts`; otherwise skipped
 * (never faked).
 */
import { test, expect } from '@playwright/test';
import { APPROVER_USER_ID, SKIP_REASON, STACK_READY, pendingRowFor, signIn, startPausedRun } from './approvalStack';

test.skip(!STACK_READY, SKIP_REASON);

test('two sessions racing to resolve the same real approval: exactly one wins, the other sees "already handled"', async ({ browser }) => {
  test.setTimeout(180_000);
  const a = await signIn(browser, 'Admin');
  const runId = await startPausedRun(a.page);
  const b = await signIn(browser, 'Approver', APPROVER_USER_ID);

  // Both sessions open the SAME pending task before either decides: the actual race.
  const rowA = await pendingRowFor(a.page, runId);
  const rowB = await pendingRowFor(b.page, runId);
  await rowA.getByRole('button', { name: /^Review approval/ }).click();
  await rowB.getByRole('button', { name: /^Review approval/ }).click();
  const dialogA = a.page.getByRole('dialog');
  const dialogB = b.page.getByRole('dialog');
  await expect(dialogA).toBeVisible();
  await expect(dialogB).toBeVisible();

  // Fire both submits together.
  await Promise.all([
    dialogA.getByRole('button', { name: 'Submit decision' }).click(),
    dialogB.getByRole('button', { name: 'Submit decision' }).click(),
  ]);

  const recorded = (d: typeof dialogA) => d.getByText('Decision recorded.');
  const handled = (d: typeof dialogA) => d.getByText('This task was already resolved by someone else.');
  // Wait until each session shows an outcome, then require exactly one of each.
  await expect(recorded(dialogA).or(handled(dialogA))).toBeVisible({ timeout: 30_000 });
  await expect(recorded(dialogB).or(handled(dialogB))).toBeVisible({ timeout: 30_000 });
  const winners = (await recorded(dialogA).count()) + (await recorded(dialogB).count());
  const losers = (await handled(dialogA).count()) + (await handled(dialogB).count());
  expect(winners).toBe(1);
  expect(losers).toBe(1);
  // Never a generic failure on either side.
  await expect(a.page.getByText(/^Failed to resolve/i)).toHaveCount(0);
  await expect(b.page.getByText(/^Failed to resolve/i)).toHaveCount(0);

  // The history lists the task exactly once, decided by one person.
  await a.page.getByRole('button', { name: 'Close' }).click();
  await a.page.getByRole('tab', { name: 'Resolved' }).click();
  const resolvedRows = a.page.locator('tr', { has: a.page.locator(`a[aria-label="Open run ${runId}"]`) });
  await expect(resolvedRows).toHaveCount(1, { timeout: 30_000 });
  await expect(resolvedRows.first()).toContainText('Approved');

  await a.context.close();
  await b.context.close();
});
