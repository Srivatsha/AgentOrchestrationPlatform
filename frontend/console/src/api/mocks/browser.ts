/**
 * File: browser.ts
 * The MSW service-worker instance used when running in the browser (dev mode with
 * `VITE_USE_MOCKS=true`). Started once from `main.tsx`, never imported by a component directly.
 */
import { setupWorker } from 'msw/browser';
import { handlers } from './handlers';

export const mockWorker = setupWorker(...handlers);
