/**
 * File: ConnectorDetail.test.tsx
 * Added 2026-11-14 (build-connector-operations-catalog); rewritten 2026-11-15 for the table layout. Component tests for
 * a connector's operations view with the narrow operations client faked: the operations table (columns, badges, Read or
 * Write, truncated description), category chips with counts (and High risk), category then search and status together,
 * the URL holding the filters and restoring them on load, the empty-filter state with Clear filters, the Schema drawer
 * (the named operation's schemas, credential scope hint and secureTextRef note) with focus returning to the button, the
 * error, 403 and unknown-connector states, the Platform features section, and the credential-safety rule: no field
 * that could hold a secret.
 */
import { fireEvent, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useLocation } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { fakeOperationsClient, renderHub } from '@/shared/test/agentHubFixtures';
import { ConnectorDetail, operationChips, operationMatches } from './ConnectorDetail';
import { OP_CLICK, OP_INJECT, OP_NAVIGATE, OP_REQUEST, OP_TYPE_INTO } from '@/shared/test/agentHubFixtures';

const VIEW = [PERMISSIONS.agentsView];

/** Shows the current URL search so tests can assert what the view wrote. */
function Search() {
  return <div data-testid="search">{useLocation().search}</div>;
}

/** Mounts the detail of one connector, optionally at a URL that already holds filters. */
function mount(type: string, client = fakeOperationsClient(), url?: string) {
  renderHub(
    <>
      <ConnectorDetail connectorType={type} onBack={() => {}} />
      <Search />
    </>,
    { codes: VIEW, url, clients: { connectorOperationsClient: client } },
  );
  return client;
}

/** The keys of the operation rows currently shown. */
function shownKeys(): string[] {
  return screen.getAllByTestId(/^operation-/).map((r) => r.getAttribute('data-testid')!.replace('operation-', ''));
}

describe('ConnectorDetail: operations table', () => {
  it('shows one row per operation with name, key, category, status, risk and description, and no Side effect column', async () => {
    mount('BrowserAutomation');
    const table = await screen.findByRole('table', { name: 'Operations of Browser Automation' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Operation', 'Category', 'Status', 'Risk', 'Description', 'Schema']);
    const inject = within(table).getByTestId('operation-inject_javascript');
    expect(within(inject).getByText('Inject JavaScript')).toBeInTheDocument();
    expect(within(inject).getByText('inject_javascript')).toHaveClass('font-mono');
    expect(within(inject).getByText('Browser session')).toBeInTheDocument();
    expect(within(inject).getByText('Planned')).toBeInTheDocument();
    expect(within(inject).getByText('High risk')).toBeInTheDocument();
    expect(within(inject).queryByText(/Writes|Read only|Changes data/)).not.toBeInTheDocument();
    expect(within(inject).queryByText('Available')).not.toBeInTheDocument();
    expect(within(screen.getByTestId('operation-click')).queryByText('High risk')).not.toBeInTheDocument();
  });

  it('marks an Available operation as Available, with no side-effect word in the row', async () => {
    mount('HttpApi');
    const request = await screen.findByTestId('operation-request');
    expect(within(request).getByText('Available')).toBeInTheDocument();
    expect(within(request).queryByText(/Writes|Read only|Changes data/)).not.toBeInTheDocument();
  });

  it('truncates the description to one line with the full text on hover and focus', async () => {
    mount('HttpApi');
    const cell = within(await screen.findByTestId('operation-request')).getByText('Sends one HTTP request.');
    expect(cell).toHaveAttribute('title', 'Sends one HTTP request.');
    expect(cell).toHaveAttribute('tabindex', '0');
    expect(cell).toHaveClass('truncate');
  });

  it('shows the engine and the source read-only in the header', async () => {
    mount('BrowserAutomation');
    expect(await screen.findByText(/source Migration/)).toBeInTheDocument();
    expect(screen.getByText('Browser')).toBeInTheDocument();
  });

  it('shows the header, a note when nothing can run, and the platform features above the table', async () => {
    mount('BrowserAutomation');
    expect(await screen.findByRole('heading', { level: 2, name: 'Browser Automation' })).toBeInTheDocument();
    expect(screen.getByText(/No operation of this connector can run yet/)).toBeInTheDocument();
    const features = await screen.findByRole('region', { name: 'Platform features' });
    expect(within(features).getByText('FileUpload')).toBeInTheDocument();
    expect(within(features).getByText('ScreenRecording')).toBeInTheDocument();
    expect(features.compareDocumentPosition(await screen.findByRole('table')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});

describe('ConnectorDetail: category chips', () => {
  it('shows All and one chip per category with counts, then High risk', async () => {
    mount('BrowserAutomation');
    const group = await screen.findByRole('group', { name: 'Filter operations by category' });
    expect(within(group).getAllByRole('button').map((b) => b.textContent)).toEqual(['All3', 'Element interaction2', 'Browser session1', 'High risk1']);
    expect(within(group).getByRole('button', { name: /^All/ })).toHaveAttribute('aria-pressed', 'true');
  });

  it('filters by category, marks the chip pressed, and goes back to All when pressed again', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    const chip = await screen.findByRole('button', { name: /^Element interaction/ });
    await user.click(chip);
    expect(chip).toHaveAttribute('aria-pressed', 'true');
    expect(shownKeys().sort()).toEqual(['click', 'type_into']);
    expect(screen.getByTestId('search')).toHaveTextContent('cat=Element+interaction');
    await user.click(chip);
    expect(chip).toHaveAttribute('aria-pressed', 'false');
    expect(shownKeys()).toHaveLength(3);
    expect(screen.getByTestId('search')).toBeEmptyDOMElement();
  });

  it('the High risk chip shows only High operations', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: /^High risk/ }));
    expect(shownKeys()).toEqual(['inject_javascript']);
  });

  it('shows no High risk chip when no operation is High', async () => {
    mount('HttpApi');
    await screen.findByRole('group', { name: 'Filter operations by category' });
    expect(screen.queryByRole('button', { name: /^High risk/ })).not.toBeInTheDocument();
  });

  it('operationChips counts categories in catalog order', () => {
    expect(operationChips([OP_CLICK, OP_TYPE_INTO, OP_INJECT]).map((c) => `${c.label}:${c.count}`)).toEqual(['Element interaction:2', 'Browser session:1', 'High risk:1']);
  });
});

describe('ConnectorDetail: search, status and category together', () => {
  it('combines the category chip with search and status', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: /^Element interaction/ }));
    await user.type(screen.getByLabelText('Search operations'), 'types');
    expect(shownKeys()).toEqual(['type_into']);
    await user.selectOptions(screen.getByLabelText('Status'), 'Available');
    expect(await screen.findByText('No operations match')).toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Status'), 'Planned');
    expect(shownKeys()).toEqual(['type_into']);
    const search = screen.getByTestId('search');
    expect(search).toHaveTextContent('cat=Element+interaction');
    expect(search).toHaveTextContent('q=types');
    expect(search).toHaveTextContent('status=Planned');
  });

  it('filters by search text across name, key, category and description', async () => {
    mount('BrowserAutomation');
    await screen.findByTestId('operation-click');
    fireEvent.change(screen.getByLabelText('Search operations'), { target: { value: 'script' } });
    expect(shownKeys()).toEqual(['inject_javascript']);
  });

  it('says so when nothing matches, and Clear filters restores every operation and the URL', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: /^Browser session/ }));
    await user.type(screen.getByLabelText('Search operations'), 'zzzz');
    expect(screen.getByText('No operations match')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(shownKeys()).toHaveLength(3);
    expect(screen.getByTestId('search')).toBeEmptyDOMElement();
    expect(screen.getByLabelText('Search operations')).toHaveValue('');
  });

  it('restores category, status and search from the URL on load', async () => {
    mount('BrowserAutomation', fakeOperationsClient(), '/agent-hub?tab=connectors&connector=BrowserAutomation&cat=Element+interaction&status=Planned&q=click');
    await screen.findByRole('table');
    expect(shownKeys()).toEqual(['click']);
    expect(screen.getByRole('button', { name: /^Element interaction/ })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByLabelText('Search operations')).toHaveValue('click');
    expect(screen.getByLabelText('Status')).toHaveValue('Planned');
    expect(screen.getByTestId('search')).toHaveTextContent('tab=connectors');
  });

  it('ignores an unknown category in the URL', async () => {
    mount('BrowserAutomation', fakeOperationsClient(), '/agent-hub?cat=Nope');
    await screen.findByRole('table');
    expect(shownKeys()).toHaveLength(3);
  });

  it('operationMatches needs every word', () => {
    expect(operationMatches(OP_REQUEST, 'http request')).toBe(true);
    expect(operationMatches(OP_REQUEST, 'http click')).toBe(false);
    expect(operationMatches(OP_CLICK, '')).toBe(true);
  });
});

describe('ConnectorDetail: Schema drawer', () => {
  it('opens the schemas of the named operation in the shared code viewer', async () => {
    const user = userEvent.setup();
    mount('HttpApi');
    await user.click(await screen.findByRole('button', { name: 'Schema for HTTP request' }));
    const drawer = await screen.findByRole('dialog', { name: 'HTTP request schema' });
    expect(within(drawer).getByTestId('input-schema-request')).toHaveAttribute('data-language', 'json');
    expect(within(drawer).getByTestId('output-schema-request')).toHaveTextContent('statusCode');
    expect(within(drawer).getByText(/Needs connector version 1.0.0/)).toBeInTheDocument();
  });

  it('says "Changes data" in the drawer of a Write operation', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: 'Schema for Click' }));
    const drawer = await screen.findByRole('dialog', { name: 'Click schema' });
    const note = within(drawer).getByTestId('changes-data-note');
    expect(within(note).getByText('Changes data')).toBeInTheDocument();
    expect(within(note).getByText('Running this operation can change data in the target system.')).toBeInTheDocument();
  });

  it('shows nothing about data changes in the drawer of a Read operation', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation', fakeOperationsClient({ listOperations: vi.fn().mockResolvedValue([OP_CLICK, OP_NAVIGATE]) }));
    await user.click(await screen.findByRole('button', { name: 'Schema for Navigate to URL' }));
    const drawer = await screen.findByRole('dialog', { name: 'Navigate to URL schema' });
    expect(within(drawer).getByTestId('schema-navigate_to_url')).toBeInTheDocument();
    expect(within(drawer).queryByTestId('changes-data-note')).not.toBeInTheDocument();
    expect(within(drawer).queryByText(/Changes data|change data|Read only|Writes/)).not.toBeInTheDocument();
  });

  it('opens the right operation, not another one', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: 'Schema for Click' }));
    const drawer = await screen.findByRole('dialog', { name: 'Click schema' });
    expect(within(drawer).getByTestId('input-schema-click')).toHaveTextContent('clickType');
    expect(within(drawer).queryByTestId('input-schema-type_into')).not.toBeInTheDocument();
    expect(within(drawer).getByText(/Planned: described only, cannot run yet/)).toBeInTheDocument();
  });

  it('closes with Escape and returns focus to the button that opened it', async () => {
    const user = userEvent.setup();
    mount('HttpApi');
    const button = await screen.findByRole('button', { name: 'Schema for HTTP request' });
    await user.click(button);
    await screen.findByRole('dialog', { name: 'HTTP request schema' });
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(button).toHaveFocus();
  });

  it('keeps focus inside the drawer when tabbing past its last control', async () => {
    const user = userEvent.setup();
    mount('HttpApi');
    await user.click(await screen.findByRole('button', { name: 'Schema for HTTP request' }));
    const drawer = await screen.findByRole('dialog', { name: 'HTTP request schema' });
    for (let i = 0; i < 30; i += 1) {
      await user.tab();
      expect(drawer).toContainElement(document.activeElement as HTMLElement);
    }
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
  it('shows secureTextRef as a credential scope reference with the hint in the schema view, and offers no field to type a secret', async () => {
    const user = userEvent.setup();
    mount('BrowserAutomation');
    await user.click(await screen.findByRole('button', { name: 'Schema for Type into' }));
    const drawer = await screen.findByRole('dialog', { name: 'Type into schema' });
    expect(within(drawer).getByText('Planned')).toBeInTheDocument();
    expect(within(drawer).getByText('browser-login')).toBeInTheDocument();
    expect(within(drawer).getByText(/Credential scope hint/)).toBeInTheDocument();
    expect(within(drawer).getByText(/credential scope reference \(secureTextRef\), never as a typed value/)).toBeInTheDocument();
    const schema = within(drawer).getByTestId('input-schema-type_into');
    expect(schema).toHaveTextContent('secureTextRef');
    expect(schema).toHaveTextContent('credentialScope');
    // Nothing in the schema view can hold a typed value.
    expect(within(drawer).queryByRole('textbox')).not.toBeInTheDocument();
    expect(drawer.querySelector('input[type="password"], textarea')).toBeNull();
    expect(OP_TYPE_INTO.inputSchemaJson).toContain('secureTextRef');
  });
});
