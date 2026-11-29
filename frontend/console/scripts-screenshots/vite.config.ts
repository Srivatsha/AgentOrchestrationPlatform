// File: vite.config.ts (scripts-screenshots)
// Dev-only Vite config for the screenshot harness (build-console-polish). Serves harness.html from the Console root with the
// same `@/` alias, Tailwind and token CSS as the real app, but swaps `vitest` for a tiny shim so the test fixtures run in a browser.
// Start: npx vite --config scripts-screenshots/vite.config.ts --port 5150   (use a 51xx or 79xx port, never 5173-5180).
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));

export default defineConfig({
  root,
  plugins: [react()],
  resolve: {
    alias: [
      { find: /^vitest$/, replacement: fileURLToPath(new URL('./vitest-shim.ts', import.meta.url)) },
      { find: '@flow-canvas', replacement: fileURLToPath(new URL('../../packages/flow-canvas/src/index.ts', import.meta.url)) },
      { find: '@', replacement: fileURLToPath(new URL('../src', import.meta.url)) },
    ],
  },
  server: { fs: { allow: [fileURLToPath(new URL('../../..', import.meta.url))] } },
});
