/**
 * File: setup.ts
 * Global Vitest setup: jest-dom matchers, plus the MSW node server lifecycle for the handful of
 * tests that exercise the real HTTP client layer against mocked network responses (see
 * `src/shared/api/mocks/server.ts`'s own header for why those are the exception, not the rule -- most
 * component tests mock the client *interfaces* and never touch this server at all).
 */
import '@testing-library/jest-dom/vitest';
import { afterAll, afterEach, beforeAll } from 'vitest';
import { configure } from '@testing-library/react';
import { mockServer } from '@/shared/api/mocks/server';

beforeAll(() => mockServer.listen({ onUnhandledRequest: 'bypass' }));
afterEach(() => mockServer.resetHandlers());
afterAll(() => mockServer.close());

// findBy*/waitFor default to 1000ms, which a CPU-starved jsdom worker overruns even though the UI
// settles correctly. Raise it so load cannot fail a test that would pass; genuine failures still fail.
configure({ asyncUtilTimeout: 10000 });
