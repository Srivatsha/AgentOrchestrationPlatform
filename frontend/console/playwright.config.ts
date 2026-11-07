// File: playwright.config.ts
// E2E config: the double-resolve race across two browser tabs (mocked network) and the run
// lifecycle against real services (run-lifecycle.spec.ts). Runs against a real Vite preview server (built app, not the dev server) so the
// E2E run exercises the actual production bundle's behavior.
import { defineConfig } from '@playwright/test';

// The preview port is overridable (E2E_PORT) so a run against an isolated real stack can use its own
// non-default port without editing this file; unset it behaves exactly as before (4173).
const PORT = process.env.E2E_PORT ?? '4173';

export default defineConfig({
  testDir: './e2e',
  timeout: 30_000,
  use: {
    baseURL: `http://localhost:${PORT}`,
  },
  webServer: {
    command: `npm run preview -- --port ${PORT}`,
    url: `http://localhost:${PORT}`,
    reuseExistingServer: true,
    timeout: 30_000,
  },
});
