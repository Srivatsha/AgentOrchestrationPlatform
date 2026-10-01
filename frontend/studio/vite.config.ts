// File: vite.config.ts
// Vite build/dev-server configuration plus the co-located Vitest configuration (the standard
// Vite+Vitest single-config-file pattern) - environment "jsdom" throughout, since this project's
// test suite spans pure-TypeScript domain logic (validator/serializer/simulator, which run fine
// under jsdom too) and real React component behavior exercised via @testing-library/react
// (NodePalette clicks, Canvas node/edge rendering, the Publish button's disabled state), per this
// chunk's own "actually exercise it in the running app" requirement.
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/setupTests.ts'],
    css: false,
  },
})
