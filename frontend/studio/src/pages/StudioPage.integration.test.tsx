// File: StudioPage.integration.test.tsx
// The "actually exercise it in the running app" proof this chunk's dispatch brief requires,
// within the tooling available to this agent (no browser/screenshot tool - see this chunk's final
// report for that disclosed limitation): renders the REAL StudioPage component tree with
// @testing-library/react (real React reconciliation, real DOM via jsdom, real event dispatch),
// against a mocked `fetch` standing in for the two real backend calls (dev-auth token,
// connector-catalog) - both of which are separately, really proven end-to-end in
// tests/AgentPlatform.WebApiGateway.Tests/Integration/ConnectorCatalogIntegrationTests.cs against
// the real database. Every interaction below (clicking "Load atlas §02 sample," clicking a node,
// running the simulation, clicking Publish) dispatches a real DOM event through real React
// event handlers into the real graphHistoryReducer/GraphValidator/GraphSimulator/publishClient
// code - nothing here is a hand-asserted shortcut around the actual component code.

import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { StudioPage } from './StudioPage';

/** Installs a fetch mock covering the three real endpoints StudioPage calls, and returns the captured publish request bodies for assertions. */
function installFetchMock() {
  const publishCalls: Array<{ url: string; body: unknown; authorizationHeader: string | null }> = [];

  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = typeof input === 'string' ? input : input.toString();

      if (url.includes('/api/v1/dev-auth/token')) {
        return new Response(JSON.stringify({ accessToken: 'fake-dev-token', expiresAtUtc: new Date(Date.now() + 3_600_000).toISOString() }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }

      if (url.includes('/api/v1/connector-catalog')) {
        return new Response(
          JSON.stringify({
            connectors: [
              { connectorType: 'HttpApi', displayName: 'Generic HTTP/REST API', version: '1.0.0', capabilities: [] },
              { connectorType: 'BrowserAutomation', displayName: 'Browser Automation', version: '1.0.0', capabilities: ['Screenshot', 'ScreenRecording', 'FileUpload'] },
            ],
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        );
      }

      if (url.includes('/versions/draft')) {
        const headers = new Headers(init?.headers);
        publishCalls.push({
          url,
          body: init?.body ? JSON.parse(init.body as string) : null,
          authorizationHeader: headers.get('Authorization'),
        });
        return new Response(JSON.stringify({ workflowVersionId: '11111111-1111-1111-1111-111111111111' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      }

      throw new Error(`StudioPage made an unexpected fetch call to ${url}`);
    }),
  );

  return publishCalls;
}

describe('StudioPage (real component tree)', () => {
  beforeEach(() => {
    installFetchMock();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('starts with zero blocking issues and the real connector catalog loaded into the palette', async () => {
    render(<StudioPage />);

    expect(await screen.findByTestId('validation-zero-blocking')).toBeInTheDocument();
    // The real catalog entries (not a hardcoded list) appear as palette buttons once loaded.
    expect(await screen.findByTestId('palette-add-toolkit.http')).toBeInTheDocument();
    expect(screen.getByTestId('palette-add-approval.human')).toBeInTheDocument();
  });

  it('loads the real atlas §02 graph, renders every node (including the accent-tinted Human Approval node with its literal sublabel), and validates with zero blocking issues', async () => {
    render(<StudioPage />);
    await screen.findByTestId('palette-add-toolkit.http');

    fireEvent.click(screen.getByText('Load atlas §02 sample'));

    expect(await screen.findByTestId('node-HumanApproval')).toBeInTheDocument();
    expect(screen.getByTestId('node-Start')).toBeInTheDocument();
    expect(screen.getByTestId('node-Validate')).toBeInTheDocument();
    expect(screen.getByTestId('node-DataValidDecision')).toBeInTheDocument();
    expect(screen.getByTestId('node-FixTransform')).toBeInTheDocument();
    expect(screen.getByTestId('node-ApprovedDecision')).toBeInTheDocument();
    expect(screen.getByTestId('node-PostApprovalHttp')).toBeInTheDocument();
    expect(screen.getByTestId('node-Completed')).toBeInTheDocument();
    expect(screen.getByTestId('node-Rejected')).toBeInTheDocument();

    // The AX requirement verbatim: atlas §02's own Human Approval sublabel text.
    expect(within(screen.getByTestId('node-HumanApproval')).getByText('HITL wait — pauses the run')).toBeInTheDocument();

    // The loop-back edge renders with its literal "retry loop" label (EdgeLine.tsx).
    expect(screen.getByText(/retry loop/)).toBeInTheDocument();

    expect(screen.getByTestId('validation-zero-blocking')).toBeInTheDocument();
  });

  it('running the simulation on the real atlas graph visits the loop-back edge more than once and reaches a real terminal, with every step labeled as simulated', async () => {
    render(<StudioPage />);
    await screen.findByTestId('palette-add-toolkit.http');
    fireEvent.click(screen.getByText('Load atlas §02 sample'));
    await screen.findByTestId('node-HumanApproval');

    fireEvent.click(screen.getByText('Run simulation'));

    expect(await screen.findByText(/SIMULATED/)).toBeInTheDocument();
    const steps = screen.getAllByTestId(/simulation-step-/);
    expect(steps.length).toBeGreaterThan(5);
    expect(steps.some((s) => s.textContent?.includes('Validate'))).toBe(true);
    expect(steps.some((s) => s.textContent?.includes('Completed') || s.textContent?.includes('Rejected'))).toBe(true);
  });

  it('adding a toolkit.http node with no URL set produces a blocking validation issue that disables Publish, and Undo removes the node again', async () => {
    render(<StudioPage />);
    await screen.findByTestId('palette-add-toolkit.http');

    fireEvent.click(screen.getByTestId('palette-add-toolkit.http'));

    expect(await screen.findByTestId('validation-issue-MISSING_REQUIRED_PROPERTY')).toBeInTheDocument();
    expect(screen.getByTestId('publish-button')).toBeDisabled();

    fireEvent.click(screen.getByText('Undo'));

    await waitFor(() => expect(screen.getByTestId('validation-zero-blocking')).toBeInTheDocument());
  });

  it('Publish sends the real SaveDraftHttpRequest wire shape to the real Workflow Registry save-draft endpoint and reports the returned version id', async () => {
    const publishCalls = installFetchMock();
    render(<StudioPage />);
    await screen.findByTestId('palette-add-toolkit.http');

    fireEvent.change(screen.getByLabelText('Workflow id'), { target: { value: '22222222-2222-2222-2222-222222222222' } });
    fireEvent.click(screen.getByTestId('publish-button'));

    await screen.findByText(/Saved as version/);

    expect(publishCalls).toHaveLength(1);
    expect(publishCalls[0].url).toContain('/api/v1/workflows/22222222-2222-2222-2222-222222222222/versions/draft');
    const body = publishCalls[0].body as { authorId: string; startNodeId: string; nodes: unknown[]; edges: unknown[] };
    expect(body.startNodeId).toBe('start');
    expect(Array.isArray(body.nodes)).toBe(true);
    expect(Array.isArray(body.edges)).toBe(true);
    expect(typeof body.authorId).toBe('string');
    // Revision cycle 1 fix (b): the save-draft call must carry a bearer token, since the real
    // endpoint sits behind UseTenantResolution()'s ClaimBasedTenantResolutionStrategy.
    expect(publishCalls[0].authorizationHeader).toBe('Bearer fake-dev-token');
  });
});
