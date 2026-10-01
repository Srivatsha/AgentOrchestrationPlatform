/**
 * File: server.ts
 * The MSW Node server instance used by component tests that exercise the real
 * `HttpWorkflowRunReadClient`/`HttpApprovalClient` against mocked network responses (as opposed
 * to component tests that mock the client *interfaces* directly, per this chunk's Definition of
 * Done -- most component tests do the latter; this server exists for the handful of tests that
 * specifically verify the HTTP client layer's own mapping/error-handling logic).
 */
import { setupServer } from 'msw/node';
import { handlers } from './handlers';

export const mockServer = setupServer(...handlers);
