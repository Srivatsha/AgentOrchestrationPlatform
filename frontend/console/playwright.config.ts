// File: playwright.config.ts
// E2E config for this chunk's one required E2E scenario: the double-resolve race across two
// browser tabs. Runs against a real Vite preview server (built app, not the dev server) so the
// E2E run exercises the actual production bundle's behavior.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './e2e',
  timeout: 30_000,
  use: {
    baseURL: 'http://localhost:4173',
  },
  webServer: {
    command: 'npm run preview -- --port 4173',
    url: 'http://localhost:4173',
    reuseExistingServer: true,
    timeout: 30_000,
  },
});
