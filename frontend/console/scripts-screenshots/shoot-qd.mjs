/**
 * File: shoot-qd.mjs
 * Dev-only. Screenshots of the step 13 (queue dispatch) harness screens with Playwright.
 * Usage: node scripts-screenshots/shoot-qd.mjs <output-dir> [port]   (run from frontend/console with the harness dev server up on the port).
 * Writes qd-<screen>-<light|dark>.png at 1280x800 (1500 tall for the item detail, 1900 for the step screens). Light for every screen, dark for qd-add and qd-queue.
 */
import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const out = path.resolve(process.argv[2] ?? 'qd-shots');
const port = process.argv[3] ?? '5190';
fs.mkdirSync(out, { recursive: true });
const jobs = [
  ['qd-add', 'light'], ['qd-add', 'dark'], ['qd-add-bulk', 'light'], ['qd-read', 'light'], ['qd-end', 'light'],
  ['qd-queue', 'light'], ['qd-queue', 'dark'], ['qd-item', 'light'],
];
const browser = await chromium.launch();
for (const [screen, theme] of jobs) {
  const page = await browser.newPage({ viewport: { width: 1280, height: screen === 'qd-queue' ? 800 : screen === 'qd-item' ? 1500 : 1900 } });
  const file = screen === 'qd-item' ? 'qd-queue' : screen;
  await page.goto(`http://localhost:${port}/scripts-screenshots/harness.html?screen=${file}&theme=${theme}`);
  await page.waitForTimeout(1500);
  if (screen === 'qd-queue' || screen === 'qd-item') {
    await page.getByRole('button', { name: /Invoice processing/ }).first().click();
    await page.waitForTimeout(800);
  }
  if (screen === 'qd-item') {
    await page.getByRole('button', { name: 'Show details of INV-10421' }).click();
    await page.waitForTimeout(800);
  }
  await page.screenshot({ path: path.join(out, `${screen}-${theme}.png`) });
  await page.close();
}
await browser.close();
