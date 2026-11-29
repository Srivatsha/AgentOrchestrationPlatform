/**
 * File: shoot-loop.mjs
 * Dev-only. Screenshots of the For Each frame harness (harness-loop.html) with Playwright.
 * Usage: node scripts-screenshots/shoot-loop.mjs <output-dir> <prefix> [port]   (run from frontend/console with the harness dev server up on the port; 5191 only).
 * Writes <prefix>-<view>-<dir>.png for the run page and Studio, vertical and horizontal, at 1000x760.
 */
import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const out = path.resolve(process.argv[2] ?? 'loop-shots');
const prefix = process.argv[3] ?? 'shot';
const port = process.argv[4] ?? '5191';
fs.mkdirSync(out, { recursive: true });
const browser = await chromium.launch();
for (const view of ['run', 'studio']) {
  for (const dir of ['vertical', 'horizontal']) {
    const page = await browser.newPage({ viewport: { width: 1000, height: 760 } });
    await page.goto(`http://localhost:${port}/scripts-screenshots/harness-loop.html?view=${view}&dir=${dir}`);
    await page.waitForTimeout(1200);
    await page.screenshot({ path: path.join(out, `${prefix}-${view}-${dir}.png`) });
    await page.close();
  }
}
await browser.close();
