/// <reference types="vite/client" />

// File: vite-env.d.ts
// Declares the app's env-var contract (see .env.example) so `import.meta.env.VITE_*` is typed
// rather than falling back to `any` everywhere it's read.
interface ImportMetaEnv {
  readonly VITE_GATEWAY_URL?: string;
  readonly VITE_USE_MOCKS?: string;
  /** Environment name shown in the header badge and footer (e.g. Dev, Staging, Production). */
  readonly VITE_ENVIRONMENT_NAME?: string;
  /** Product version shown in the footer, injected by the build. */
  readonly VITE_APP_VERSION?: string;
  /** Build identifier (commit or build number) shown in the footer. */
  readonly VITE_APP_BUILD?: string;
  /** Optional external documentation URL for the header Help and footer Docs links; empty or unset means the in-app guide at /help. */
  readonly VITE_DOCS_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
