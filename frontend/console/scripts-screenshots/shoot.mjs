/**
 * File: shoot.mjs
 * Dev-only (build-console-polish). Takes the screenshots of the harness with Playwright.
 * Usage: node scripts-screenshots/shoot.mjs <before|after|after2a> [port] [screens]
 * Writes docs/screenshots/console-polish/<prefix>-<screen>-<light|dark>.png (1280 wide). Run from frontend/console with the harness
 * dev server already started on the port (default 5150). The "after" run also captures the agent editor's Input and output tab
 * (the field list) and its Advanced tab, which did not exist before.
 */
import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const prefix = process.argv[2] ?? 'before';
const port = process.argv[3] ?? '5150';
const out = path.resolve('..', '..', 'docs', 'screenshots', 'console-polish');
fs.mkdirSync(out, { recursive: true });
// An optional 4th argument picks the screens (comma separated), e.g. agent,tool,connection.
const screens = (process.argv[4] ?? 'agent,agent-draft,tool,connection,dashboard,hub').split(',');
const browser = await chromium.launch();
for (const theme of ['light', 'dark']) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
  for (const screen of screens) {
    await page.goto(`http://localhost:${port}/scripts-screenshots/harness.html?screen=${screen}&theme=${theme}`);
    await page.waitForTimeout(1500);
    await page.screenshot({ path: path.join(out, `${prefix}-${screen}-${theme}.png`) });
    if (prefix === 'after2a' && screen === 'tool') {
      // The tool page's Settings tab, as a second view of the same layout.
      await page.getByRole('tab', { name: 'Settings' }).click();
      await page.waitForTimeout(400);
      await page.screenshot({ path: path.join(out, `${prefix}-tool-settings-${theme}.png`) });
    }
    if (prefix === 'after' && screen === 'agent') {
      // The left nav on its own (Agent Hub is the active item), for the nav comparison.
      await page.locator('aside:has(nav)').screenshot({ path: path.join(out, `${prefix}-nav-${theme}.png`) });
      await page.getByRole('tab', { name: 'Instructions' }).click();
      await page.waitForTimeout(400);
      await page.screenshot({ path: path.join(out, `${prefix}-agent-instructions-${theme}.png`) });
      await page.getByRole('tab', { name: 'Input and output' }).click();
      await page.locator('main').evaluate((el) => el.scrollTo(0, 560));
      await page.waitForTimeout(400);
      await page.screenshot({ path: path.join(out, `${prefix}-agent-schema-${theme}.png`) });
      await page.getByRole('tab', { name: 'Advanced' }).click();
      await page.waitForTimeout(400);
      await page.screenshot({ path: path.join(out, `${prefix}-agent-advanced-${theme}.png`) });
    }
  }
  await page.close();
}
await browser.close();
