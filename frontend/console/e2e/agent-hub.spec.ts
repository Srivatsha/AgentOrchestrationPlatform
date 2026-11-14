/**
 * File: agent-hub.spec.ts
 * Browser test of the Agent Hub against REAL services (no mocked network), added by build-library-console.
 * It walks the whole authoring path with the dev token issuer's seeded Dev Tenant users:
 *  1. An Author creates a tool that WRITES and names a credential scope, and saves it. The Author is offered no
 *     Publish button (publishing needs tools.publish).
 *  2. An Approver (a different person, so the maker-checker rule is satisfied) publishes that tool.
 *  3. The Author creates an agent, pins the published tool and saves; the Approver publishes the agent.
 *  4. An Admin creates a project and a workflow, adds an agent step in Workflow Studio, picks the agent and its
 *     Published version, saves the workflow, and the Agent Hub's "Where used" then lists that workflow.
 *
 * Needs the real stack (the Platform API and SQL Server with the seeded Dev Tenant users Aaron Author, Maya
 * Approver and Alice Admin). The Agent Runner is NOT needed: nothing is run. Set `E2E_REAL_STACK=1` to run it;
 * otherwise it is skipped (never faked). Ports and the database are chosen by whoever starts the stack, through
 * environment variables only (`E2E_PORT` for the Console preview, `VITE_GATEWAY_URL` for the API it proxies to).
 * Every name carries a timestamp, so the test can be re-run against the same database.
 */
import { test, expect, type Browser, type BrowserContext, type Page } from '@playwright/test';

test.skip(!process.env.E2E_REAL_STACK, 'Needs the real stack: set E2E_REAL_STACK=1 (Platform API, SQL Server, the seeded Dev Tenant users).');

const TENANT = 'Dev Tenant';
const STAMP = Date.now();
const TOOL_NAME = `e2e_lookup_${STAMP}`;
const AGENT_NAME = `E2E agent ${STAMP}`;
const PROJECT_NAME = `E2E project ${STAMP}`;
const WORKFLOW_NAME = `E2E workflow ${STAMP}`;

/**
 * Signs in through the dev sign-in form as a named seeded user in the Dev Tenant.
 * @param browser The Playwright browser.
 * @param userLabel The start of the user's option text, for example `Aaron Author`.
 * @returns The new context and its page, landed after sign-in. The session lives in memory only, so every
 * later navigation happens inside the app (a full page load would sign the user out).
 */
async function signInAs(browser: Browser, userLabel: string): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();
  await page.goto('/login');
  const user = page.locator('#devUser');
  await expect(user.locator('option', { hasText: userLabel })).toHaveCount(1, { timeout: 30_000 });
  await user.selectOption({ label: await user.locator('option', { hasText: userLabel }).first().innerText() });
  await page.locator('#devTenant').selectOption({ label: TENANT });
  await page.click('button[type=submit]');
  await expect(page.locator('nav').getByText('Execution', { exact: true })).toBeVisible({ timeout: 30_000 });
  return { context, page };
}

/** Opens the Agent Hub from the nav and selects one of its tabs. */
async function openHubTab(page: Page, tab: 'Agents' | 'Tools'): Promise<void> {
  await page.click('nav a[href^="/agent-hub"]');
  await expect(page.getByRole('heading', { level: 1, name: 'Agent Hub' })).toBeVisible();
  await page.getByRole('tab', { name: tab }).click();
  await expect(page.getByRole('region', { name: tab })).toBeVisible();
}

/** Opens one item's editor from its row in the current table. */
async function openItem(page: Page, name: string): Promise<void> {
  await page.getByRole('button', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name })).toBeVisible({ timeout: 30_000 });
}

/** Confirms the publish dialog for the given version number and waits for the success notice. */
async function publishVersion(page: Page, version: number): Promise<void> {
  await page.getByRole('button', { name: `Publish version ${version}` }).click();
  await page.getByRole('dialog').getByRole('button', { name: `Publish version ${version}` }).click();
  await expect(page.getByText(`Version ${version} is published`)).toBeVisible({ timeout: 30_000 });
}

test('create a tool and an agent, publish both (maker-checker), and pin the agent in a workflow in Studio', async ({ browser }) => {
  test.setTimeout(240_000);

  // 1. The Author creates a Write tool with a credential scope NAME and saves it; there is no Publish button for an Author.
  {
    const { context, page } = await signInAs(browser, 'Aaron Author');
    await openHubTab(page, 'Tools');
    await page.getByRole('button', { name: 'New tool' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Name').fill(TOOL_NAME);
    await dialog.getByLabel('Description').fill('Looks up an order (e2e)');
    await dialog.getByRole('button', { name: 'Create tool' }).click();
    await expect(page.getByRole('heading', { level: 2, name: TOOL_NAME })).toBeVisible({ timeout: 30_000 });

    // The connector comes from the connector catalog; when this stack has registered none, the editor offers a text box instead.
    await expect(page.getByLabel('Connector')).toBeEnabled({ timeout: 30_000 });
    const connector = page.getByLabel('Connector');
    if ((await connector.evaluate((el) => el.tagName)) === 'SELECT') await connector.selectOption({ index: 1 });
    else await connector.fill('HttpApi');
    await page.getByLabel('Side effect').selectOption('Write');
    await page.getByLabel('Credential target type').fill('Salesforce');
    await page.getByLabel('Credential scope name').fill('e2e-write');
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByText('Draft saved.')).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText(/a different person must publish it/)).toBeVisible();
    await expect(page.getByRole('button', { name: /^Publish version/ })).toHaveCount(0);
    await context.close();
  }

  // 2. A different person (the Approver) publishes the tool.
  {
    const { context, page } = await signInAs(browser, 'Maya Approver');
    await openHubTab(page, 'Tools');
    await openItem(page, TOOL_NAME);
    await publishVersion(page, 1);
    await context.close();
  }

  // 3. The Author creates an agent that pins the published tool; the Approver publishes the agent.
  {
    const { context, page } = await signInAs(browser, 'Aaron Author');
    await openHubTab(page, 'Agents');
    await page.getByRole('button', { name: 'New agent' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByLabel('Name').fill(AGENT_NAME);
    await dialog.getByRole('button', { name: 'Create agent' }).click();
    await expect(page.getByRole('heading', { level: 2, name: AGENT_NAME })).toBeVisible({ timeout: 30_000 });
    await page.getByLabel('Instructions').fill('Look up the order the user names and summarise it.');
    await page.getByLabel('Add a tool').selectOption({ label: `${TOOL_NAME} v1` });
    await page.getByRole('button', { name: 'Save draft' }).click();
    await expect(page.getByText('Draft saved.')).toBeVisible({ timeout: 30_000 });
    await context.close();
  }
  {
    const { context, page } = await signInAs(browser, 'Maya Approver');
    await openHubTab(page, 'Agents');
    await openItem(page, AGENT_NAME);
    await publishVersion(page, 1);
    await context.close();
  }

  // 4. The Admin creates a project and a workflow and pins the agent (and its Published version) in Studio.
  const { context, page } = await signInAs(browser, 'Alice Admin');
  await page.click('nav a[href^="/projects"]');
  await page.getByRole('button', { name: 'New project' }).click();
  await page.locator('#project-name').fill(PROJECT_NAME);
  await page.getByRole('dialog').getByRole('button', { name: 'Create project' }).click();
  await expect(page.getByRole('heading', { name: PROJECT_NAME }).first()).toBeVisible({ timeout: 30_000 });

  await page.click('nav a[href^="/workflow-studio"]');
  const picker = page.getByLabel('Current project');
  await picker.selectOption({ label: PROJECT_NAME });
  await page.getByRole('button', { name: 'New workflow' }).click();
  await page.locator('#studio-new-workflow-name').fill(WORKFLOW_NAME);
  await page.getByRole('dialog').getByRole('button', { name: 'Create workflow' }).click();
  await expect(page.getByText('Loading workflow…')).toHaveCount(0, { timeout: 30_000 });

  // A new, empty workflow opens with a "Start from a template" dialog: dismiss it, then add the agent step from the palette.
  const templates = page.getByRole('dialog').filter({ has: page.getByRole('heading', { name: 'Start from a template' }) });
  await expect(templates).toBeVisible({ timeout: 30_000 });
  await page.keyboard.press('Escape');
  await expect(templates).toHaveCount(0);
  // Add the step AFTER the start node so it is connected (a disconnected node would fail the reachability check and block saving).
  await page.getByRole('button', { name: 'Add a step after Start / End' }).click({ force: true });
  await page.getByLabel('Search node types').fill('agent');
  await page.getByRole('group', { name: /Actions|Agents?/ }).getByRole('button', { name: /^Agent/ }).first().click();
  const agentSelect = page.getByTestId('agent-pin-picker').getByLabel(/^Agent \*/);
  await expect(agentSelect.locator('option', { hasText: AGENT_NAME })).toHaveCount(1, { timeout: 30_000 });
  await agentSelect.selectOption({ label: AGENT_NAME });
  const versionSelect = page.getByTestId('agent-pin-picker').getByLabel(/Agent version/);
  await expect(versionSelect.locator('option', { hasText: 'v1 - Published' })).toHaveCount(1, { timeout: 30_000 });
  await versionSelect.selectOption({ label: 'v1 - Published' });
  await expect(page.getByTestId('agent-pin-status')).toContainText('Published');
  await expect(page.getByTestId('agent-newer-version')).toHaveCount(0);

  await page.getByTestId('publish-button').click();
  await expect(page.getByText('Version saved.')).toBeVisible({ timeout: 30_000 });

  // The Agent Hub now lists the workflow under the agent's "Where used".
  await openHubTab(page, 'Agents');
  await page.getByRole('button', { name: `Where ${AGENT_NAME} is used` }).click();
  await expect(page.getByRole('dialog').getByRole('link', { name: WORKFLOW_NAME })).toBeVisible({ timeout: 30_000 });
  await context.close();
});
