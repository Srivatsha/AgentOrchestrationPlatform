/// <reference types="vite/client" />

// File: vite-env.d.ts
// Declares the app's env-var contract (see .env.example) so `import.meta.env.VITE_*` is typed
// rather than falling back to `any` everywhere it's read.
interface ImportMetaEnv {
  readonly VITE_GATEWAY_URL?: string;
  readonly VITE_USE_MOCKS?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
