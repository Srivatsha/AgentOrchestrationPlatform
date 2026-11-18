/**
 * File: handlers.ts
 * MSW request handlers for the dev mock layer. There are none: every Gateway route the Console reads
 * (runs, approvals and their detail, timelines, cancel, rerun, resolve) is real and falls through to
 * the real network (or Vite's `/api` proxy) even when the mock worker is running. Component tests
 * mock the client interfaces instead of the network; tests of a real HTTP client add their own
 * request handlers with `mockServer.use(...)`.
 */
import type { RequestHandler } from 'msw';

/** The default handlers: none. */
export const handlers: RequestHandler[] = [];
