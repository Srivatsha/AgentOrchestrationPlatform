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

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const gatewayTarget = env.VITE_GATEWAY_URL || 'http://localhost:5000';

  return {
    plugins: [react()],
    server: {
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
      setupFiles: ['./src/test/setup.ts'],
      globals: true,
      // Playwright owns ./e2e entirely (its own `test()` from @playwright/test, a different
      // runner) -- Vitest's default glob would otherwise also pick those files up and fail to
      // parse them as its own tests.
      exclude: ['**/node_modules/**', './e2e/**'],
    },
  };
});
