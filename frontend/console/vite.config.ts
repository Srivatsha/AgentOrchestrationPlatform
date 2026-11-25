// File: vite.config.ts
// Dev server configuration. The one non-obvious piece is the `/api` proxy: the real gateway
// (AgentPlatform.WebApiGateway.Api) has no CORS policy configured (verified by reading its
// Program.cs -- there is no `AddCors`/`UseCors` anywhere in the gateway's source), and this chunk
// is not authorized to add one (`src/` is out of bounds for this chunk). Proxying `/api` through
// Vite's own dev server means the browser only ever talks to same-origin `http://localhost:5174`,
// and Vite's Node process makes the actual server-to-server call to the gateway -- no CORS
// preflight is involved on that hop. This is a dev-only convenience; a real deployment would put
// both apps behind a real reverse proxy / API gateway instead.
import { loadEnv } from 'vite';
import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import { fileURLToPath } from 'node:url';

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const gatewayTarget = env.VITE_GATEWAY_URL || 'http://localhost:5000';

  return {
    plugins: [react()],
    // `@/` points at src/ and `@flow-canvas` at the reusable canvas package's entry (tsconfig.app.json paths mirrors both).
    // The package lives outside this folder, so it has no node_modules above it: `dedupe` makes Vite resolve its bare
    // `react` imports from THIS project's node_modules, which also guarantees a single React copy.
    resolve: {
      alias: {
        '@flow-canvas': fileURLToPath(new URL('../packages/flow-canvas/src/index.ts', import.meta.url)),
        '@': fileURLToPath(new URL('./src', import.meta.url)),
      },
      dedupe: ['react', 'react-dom', '@testing-library/react'],
    },
    server: {
      // The flow-canvas package sits beside this folder (frontend/packages), outside the default serve root.
      fs: { allow: [fileURLToPath(new URL('..', import.meta.url))] },
      port: 5174,
      proxy: {
        '/api': {
          target: gatewayTarget,
          changeOrigin: true,
          secure: false,
        },
      },
    },
    test: {
      environment: 'jsdom',
      setupFiles: ['./src/shared/test/setup.ts'],
      globals: true,
      // Under a loaded machine (101 jsdom files in parallel, or several runs at once) the Vitest
      // default 5s test / hook timeout is the dominant cause of "passes alone, fails in a full run".
      // The limit is generous because a healthy test takes well under a second either way; a real
      // hang still fails, just later. The matching findBy/waitFor limit is in src/shared/test/setup.ts.
      // Each file gets its own jsdom (about 300 MB resident). One worker per core (12 here) on a 16 GB
      // machine that also runs SQL Server, the IDE and other agents pushes the box into swap, and workers
      // then time out starting ("Timeout waiting for worker to respond") or stall past any test timeout.
      // Capping the pool bounds the memory; override with VITEST_MAX_WORKERS on a bigger machine.
      maxWorkers: Number(process.env.VITEST_MAX_WORKERS ?? 4),
      testTimeout: 30000,
      hookTimeout: 30000,
      // Playwright owns ./e2e entirely (its own `test()` from @playwright/test, a different
      // runner) -- Vitest's default glob would otherwise also pick those files up and fail to
      // parse them as its own tests.
      exclude: ['**/node_modules/**', './e2e/**'],
      // The default pattern plus the reusable canvas package's own tests (one `npx vitest run` covers both).
      include: ['**/*.{test,spec}.?(c|m)[jt]s?(x)', '../packages/flow-canvas/src/**/*.{test,spec}.{ts,tsx}'],
    },
  };
});
