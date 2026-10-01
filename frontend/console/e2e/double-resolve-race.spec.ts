/**
 * File: double-resolve-race.spec.ts
 * This chunk's one required E2E scenario: two browser tabs racing to resolve the same approval
 * task. Every network call this test depends on is intercepted at the Playwright level (service
 * workers are blocked for this test's contexts so MSW cannot also claim a route), not because
 * this chunk doesn't trust its own `HttpApprovalClient`, but because the real gateway's
 * `POST /api/v1/approvals/{taskId}/resolve` is wired to `UnavailableApprovalTaskService` today
 * and always returns 503 (a known, logged gap -- see `.claude/build-status.md`'s
 * `build-console-ui` row and its 2026-10-01 Escalation log entry) -- it can
 * never itself produce the 409 this race depends on. This test fakes exactly that one server
 * behavior (first resolve -> 204, second resolve for the same task -> 409) and then proves the
 * REAL app code -- `HttpApprovalClient`, `useResolveApproval`, `ApprovalResolveDialog` -- reacts
 * to it correctly end to end in two real, independent browser tabs.
 */
import { test, expect, type Page } from '@playwright/test';

const TASK_ID = 'race-task-1';

/** A minimal, unsigned-but-well-formed JWT the client's `decodeJwtPayload` can read. Never
 * verified client-side (see `src/auth/jwt.ts`'s own header) -- only its claims shape matters. */
function fakeJwt(role: string): string {
  const header = Buffer.from(JSON.stringify({ alg: 'none', typ: 'JWT' })).toString('base64url');
  const payload = Buffer.from(
    JSON.stringify({
      sub: 'e2e-approver',
      tenant_id: '11111111-1111-1111-1111-111111111111',
      role,
      exp: Math.floor(Date.now() / 1000) + 3600,
    }),
  ).toString('base64url');
  return `${header}.${payload}.`;
}

/** Wires one page's network to a shared, module-level resolution state so two independent pages
 * can race against the SAME fake backend. */
async function mockBackendFor(page: Page, resolvedTaskIds: Set<string>) {
  await page.route('**/api/v1/dev-auth/token', async (route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ accessToken: fakeJwt('Approver'), expiresAtUtc: new Date(Date.now() + 3600_000).toISOString() }),
    });
  });

  await page.route(/\/api\/v1\/approvals(\?.*)?$/, async (route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify([
        {
          taskId: TASK_ID,
          runId: 'run-race-1',
          assignee: 'e2e-approver',
          reason: 'Race-condition fixture task',
          createdAt: new Date().toISOString(),
          slaDueAt: new Date(Date.now() + 3600_000).toISOString(),
          status: 'Pending',
        },
      ]),
    });
  });

  await page.route(/\/api\/v1\/approvals\/[^/]+\/resolve$/, async (route) => {
    if (resolvedTaskIds.has(TASK_ID)) {
      await route.fulfill({
        status: 409,
        contentType: 'application/json',
        body: JSON.stringify({ title: 'Approval task has already been resolved.' }),
      });
      return;
    }
    resolvedTaskIds.add(TASK_ID);
    await route.fulfill({ status: 204, body: '' });
  });
}

test('two tabs racing to resolve the same approval task: the second is told "already handled", never a generic error', async ({
  browser,
}) => {
  const resolvedTaskIds = new Set<string>();

  const contextA = await browser.newContext({ serviceWorkers: 'block' });
  const contextB = await browser.newContext({ serviceWorkers: 'block' });
  const pageA = await contextA.newPage();
  const pageB = await contextB.newPage();

  await mockBackendFor(pageA, resolvedTaskIds);
  await mockBackendFor(pageB, resolvedTaskIds);

  for (const page of [pageA, pageB]) {
    await page.goto('/login');
    await page.selectOption('#role', 'Approver');
    await page.click('button[type=submit]');
    await page.waitForURL('**/runs');
    await page.click('nav a[href="/approvals"]');
    await page.waitForSelector('text=Race-condition fixture task');
  }

  // Both tabs open the resolve dialog for the SAME task before either submits -- this is the
  // actual race: both users looked at a still-pending task at the same time.
  await pageA.click('button[aria-label^="Resolve approval"]');
  await pageB.click('button[aria-label^="Resolve approval"]');

  await pageA.click('button:has-text("Submit decision")');
  await expect(pageA.getByText('Decision recorded.')).toBeVisible();

  await pageB.click('button:has-text("Submit decision")');
  await expect(pageB.getByText('This task was already resolved by someone else.')).toBeVisible();

  // The second tab must never show a generic failure for this expected race.
  await expect(pageB.getByText(/^Failed to resolve/i)).toHaveCount(0);

  await contextA.close();
  await contextB.close();
});
