/**
 * File: main.tsx
 * App entry point. Imports the shared token stylesheet before any component styles (per
 * `tokens.css`'s README), then conditionally starts the MSW mock worker -- gated behind
 * `VITE_USE_MOCKS`, off by default, never started in a real/production build -- before rendering
 * the app, so the two mocked routes (`GET /api/v1/runs`, `GET /api/v1/approvals`) are intercepted
 * from the very first request rather than racing the app's own initial fetches.
 * Updated 2026-11-11 (build-console-brand): imports the bundled Public Sans and IBM Plex Mono font files.
 */
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
// Bundled fonts (no outside font service at run time): Public Sans for UI and headings, IBM Plex Mono for code.
// Latin subsets only; the --font-* tokens in tokens.css fall back to system stacks for other scripts.
import '@fontsource/public-sans/latin-400.css';
import '@fontsource/public-sans/latin-500.css';
import '@fontsource/public-sans/latin-600.css';
import '@fontsource/public-sans/latin-700.css';
import '@fontsource/ibm-plex-mono/latin-400.css';
import '@fontsource/ibm-plex-mono/latin-500.css';
import './index.css';
import App from './App.tsx';
import { initTheme } from './theme/themePreference';

// Idempotent with index.html's inline script, which applies the same choice before first paint.
initTheme();

/**
 * Starts the MSW mock worker when explicitly opted into via `VITE_USE_MOCKS=true`.
 * @returns A promise that resolves once the worker is ready (or immediately, if mocks are off).
 * @remarks
 * Steps:
 * 1. Read `VITE_USE_MOCKS` from Vite's env -- defaults to off, so a real run never mocks anything.
 * 2. Dynamically import the browser worker only when needed, so it never ships in a build where
 *    mocking is disabled.
 * 3. Start it in `onUnhandledRequest: 'bypass'` mode -- every route this app doesn't explicitly
 *    mock (dev-auth, run detail, approval resolve) passes straight through to the real gateway.
 */
async function enableMocksIfConfigured(): Promise<void> {
  if (import.meta.env.VITE_USE_MOCKS !== 'true') {
    return;
  }
  const { mockWorker } = await import('./api/mocks/browser');
  await mockWorker.start({ onUnhandledRequest: 'bypass' });
}

enableMocksIfConfigured().then(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  );
});
