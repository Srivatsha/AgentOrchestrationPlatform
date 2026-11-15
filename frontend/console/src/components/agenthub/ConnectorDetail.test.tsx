/**
 * File: ConnectorDetail.test.tsx
 * Added 2026-11-14 (build-connector-operations-catalog). Component tests for a connector's operations view with the
 * narrow operations client faked: operations grouped by category, the Available, Planned and High-risk badges, the
 * Read or Write indicator, search and status filtering, the "no match" and "no operations" empty states, the error,
 * 403 and unknown-connector states, the Platform features section, and the credential-safety rule: `secureTextRef`
 * is shown as a credential scope reference with its hint and the view offers no field to type a secret into.
 */
import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../api/errors';
import { PERMISSIONS } from '../../auth/permissions';
import { fakeOperationsClient, renderHub } from '../../test/agentHubFixtures';
import { ConnectorDetail, operationMatches } from './ConnectorDetail';
import { OP_CLICK, OP_REQUEST, OP_TYPE_INTO } from '../../test/agentHubFixtures';

const VIEW = [PERMISSIONS.agentsView];

/** Mounts the detail of one connector. */
function mount(type: string, client = fakeOperationsClient()) {
  renderHub(<ConnectorDetail connectorType={type} onBack={() => {}} />, { codes: VIEW, clients: { connectorOperationsClient: client } });
  return client;
}

describe('ConnectorDetail: operations', () => {
  it('groups operations by category with a count per group', async () => {
    mount('BrowserAutomation');
    expect(await screen.findByRole('region', { name: 'Element interaction' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 4, name: 'Element interaction (2)' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 4, name: 'Browser session (1)' })).toBeInTheDocument();
  });

  it('marks Planned operations as described only and never usable, and flags High risk and side effect', async () => {
    mount('BrowserAutomation');
    const inject = await screen.findByTestId('operation-inject_javascript');
    expect(within(inject).getByText('Planned')).toBeInTheDocument();
    expect(within(inject).getByText('High risk')).toBeInTheDocument();
    expect(within(inject).getByText('Writes')).toBeInTheDocument();
    expect(within(inject).getByText(/Planned: described only, cannot run yet/)).toBeInTheDocument();
    expect(within(inject).queryByText('Available')).not.toBeInTheDocument();
    expect(within(screen.getByTestId('operation-click')).queryByText('High risk')).not.toBeInTheDocument();
  });

  it('marks an Available operation as Available, with its Writes indicator, and no planned warning', async () => {
    mount('HttpApi');
    const request = await screen.findByTestId('operation-request');
    expect(within(request).getByText('Available')).toBeInTheDocument();
    expect(within(request).getByText('Writes')).toBeInTheDocument();
    expect(within(request).queryByText(/cannot run yet/)).not.toBeInTheDocument();
  });

  it('shows the engine and the source read-only in the header', async () => {
    mount('BrowserAutomation');
    expect(await screen.findByText(/source Migration/)).toBeInTheDocument();
    expect(screen.getByText('Browser')).toBeInTheDocument();
  });

  it('shows the header, a note when nothing can run, and the platform features', async () => {
    mount('BrowserAutomation');
    expect(await screen.findByRole('heading', { level: 2, name: 'Browser Automation' })).toBeInTheDocument();
    expect(screen.getByText(/No operation of this connector can run yet/)).toBeInTheDocument();
    const features = screen.getByRole('region', { name: 'Platform features' });
    expect(within(features).getByText('FileUpload')).toBeInTheDocument();
    expect(within(features).getByText('ScreenRecording')).toBeInTheDocument();
  });

  it('shows the input and output schema in the shared code viewer when expanded', async () => {
    mount('HttpApi');
    const request = await screen.findByTestId('operation-request');
    expect(within(request).queryByTestId('input-schema-request')).not.toBeInTheDocument();
    fireEvent.click(within(request).getByRole('button', { name: /Show schemas/ }));
    expect(within(request).getByTestId('input-schema-request')).toHaveAttribute('data-language', 'json');
    expect(within(request).getByTestId('output-schema-request')).toHaveTextContent('statusCode');
    expect(within(request).getByRole('button', { name: /Hide schemas/ })).toHaveAttribute('aria-expanded', 'true');
  });
});

describe('ConnectorDetail: search and status filter', () => {
  it('filters by search text across name, key, category and description', async () => {
    mount('BrowserAutomation');
    await screen.findByTestId('operation-click');
    fireEvent.change(screen.getByLabelText('Search operations'), { target: { value: 'script' } });
    expect(screen.getByTestId('operation-inject_javascript')).toBeInTheDocument();
    expect(screen.queryByTestId('operation-click')).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 4, name: /Element interaction/ })).not.toBeInTheDocument();
  });

  it('filters by status', async () => {
    mount('BrowserAutomation');
    await screen.findByTestId('operation-click');
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Available' } });
    expect(await screen.findByText('No operations match')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'Planned' } });
    expect(screen.getByTestId('operation-click')).toBeInTheDocument();
  });

  it('says so when a search matches nothing', async () => {
    mount('HttpApi');
    await screen.findByTestId('operation-request');
    fireEvent.change(screen.getByLabelText('Search operations'), { target: { value: 'zzzz' } });
    expect(screen.getByText('No operations match')).toBeInTheDocument();
  });

  it('operationMatches needs every word', () => {
    expect(operationMatches(OP_REQUEST, 'http request')).toBe(true);
    expect(operationMatches(OP_REQUEST, 'http click')).toBe(false);
    expect(operationMatches(OP_CLICK, '')).toBe(true);
  });
});

describe('ConnectorDetail: states', () => {
  it('shows loading, then an empty state for a connector with no operations', async () => {
    let resolve!: (v: unknown) => void;
    mount('Slack', fakeOperationsClient({ listOperations: vi.fn().mockReturnValue(new Promise((r) => (resolve = r))) }));
    expect(screen.getByText(/Loading this connector.s operations/)).toBeInTheDocument();
    resolve([]);
    expect(await screen.findByText('No operations')).toBeInTheDocument();
  });

  it('shows an error with Retry, and retries', async () => {
    const listOperations = vi.fn().mockRejectedValueOnce(new ApiError('boom', 500, 'unknown')).mockResolvedValueOnce([OP_REQUEST]);
    mount('HttpApi', fakeOperationsClient({ listOperations }));
    expect(await screen.findByText('boom')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByTestId('operation-request')).toBeInTheDocument();
  });

  it('explains a 403 with no Retry', async () => {
    mount('HttpApi', fakeOperationsClient({ listOperations: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) }));
    expect(await screen.findByText(/do not have permission to view this connector.s operations/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });

  it('says so for a connector that is not registered', async () => {
    mount('Nope', fakeOperationsClient({ listOperations: vi.fn().mockRejectedValue(new ApiError('nf', 404, 'not-found')) }));
    expect(await screen.findByText('Connector not found')).toBeInTheDocument();
  });
});

describe('ConnectorDetail: secret text is a credential scope reference only', () => {
  it('shows secureTextRef as a credential scope reference with the hint, and offers no field to type a secret', async () => {
    mount('BrowserAutomation');
    const typeInto = await screen.findByTestId('operation-type_into');
    expect(within(typeInto).getByText('Planned')).toBeInTheDocument();
    expect(within(typeInto).getByText('browser-login')).toBeInTheDocument();
    expect(within(typeInto).getByText(/Credential scope hint/)).toBeInTheDocument();

    fireEvent.click(within(typeInto).getByRole('button', { name: /Show schemas/ }));
    expect(within(typeInto).getByText(/credential scope reference \(secureTextRef\), never as a typed value/)).toBeInTheDocument();
    // The schema, as text in the viewer, declares the reference as a scope name.
    const schema = within(typeInto).getByTestId('input-schema-type_into');
    expect(schema).toHaveTextContent('secureTextRef');
    expect(schema).toHaveTextContent('credentialScope');
    // Nothing on this view can hold a typed value: no text box, password box or text area for the operation.
    expect(within(typeInto).queryByRole('textbox')).not.toBeInTheDocument();
    expect(typeInto.querySelector('input[type="password"], textarea')).toBeNull();
    expect(OP_TYPE_INTO.inputSchemaJson).toContain('secureTextRef');
  });
});
