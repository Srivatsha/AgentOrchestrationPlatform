/**
 * File: LinkQueries.test.tsx
 * Added 2026-11-27 (build-project-connections-b, B4; mockup screen 9, SE-B19). Tests of picking queries in a project link: step 2 shows each
 * item's kind label, lists items waiting for the connection's approval disabled with "(waiting for approval)", shows the "In a workflow"
 * card when a query is offered and the note that items added later are not given until the link is changed; the link approval view shows each
 * picked item's description and, for a query, what it reads.
 */
import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { LINK_ASSET_SHARED, LINK_CONN, LINK_PROJECT_ME, LINK_REV_PENDING, fakeLinksClient, fakeLoginsForLinks, revisionView, sqlChoices } from '@/shared/test/projectLinksFixtures';
import { LinkApprovalDialog } from './LinkApprovalPanel';
import { LinkProjectDialog } from './LinkProjectDialog';

const CHOICES = sqlChoices({
  operations: [
    { key: 'read.invoices', displayName: 'Read invoices', kind: 'readTable', kindLabel: 'Table' },
    { key: 'open_invoices', displayName: 'Open invoices', kind: 'approvedQuery', kindLabel: 'Query' },
    { key: 'read.v_open', displayName: 'Open view', kind: 'readTable', kindLabel: 'Indexed view' },
  ],
  waitingOperations: [{ key: 'late_invoices', displayName: 'Late invoices', kindLabel: 'Query' }],
});

/** Opens step 2 with the query choices. */
async function toStep2() {
  const links = fakeLinksClient({ getChoices: vi.fn().mockResolvedValue(CHOICES) });
  renderHub(<LinkProjectDialog mode="create" connection={LINK_CONN} chooseProjects={[LINK_PROJECT_ME]} onClose={vi.fn()} onSubmitted={vi.fn()} />, { clients: { projectLinksClient: links, credentialLoginsClient: fakeLoginsForLinks() } });
  fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_ME.id } });
  await screen.findByTestId('kind-line');
  fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: LINK_ASSET_SHARED } });
  fireEvent.click(screen.getByRole('button', { name: 'Next: data it can read' }));
  await screen.findByText(/Data it can read/);
  fireEvent.click(screen.getByLabelText('Only what I pick'));
  return links;
}

describe('Link step 2 with queries', () => {
  it('shows kind labels, waiting items disabled, the In a workflow card and the later-items note', async () => {
    await toStep2();
    const table = screen.getByRole('table', { name: 'Items this project may use' });
    const rows = within(table);
    expect(rows.getByText('Table')).toBeInTheDocument();
    expect(rows.getAllByText('Query')).toHaveLength(2);
    expect(rows.getByText('Indexed view')).toBeInTheDocument();
    const waiting = within(screen.getByTestId('waiting-late_invoices'));
    expect(waiting.getByText('Late invoices (waiting for approval)')).toBeInTheDocument();
    expect(waiting.getByRole('checkbox')).toBeDisabled();
    expect(screen.getByTestId('in-a-workflow')).toHaveTextContent('Run tool step');
    expect(screen.getByTestId('in-a-workflow')).toHaveTextContent('@name');
    expect(screen.getByTestId('later-note')).toHaveTextContent('Items added later are not given to this project until its link is changed.');
  });

  it('does not offer a waiting item for ticking, so only approved keys can be sent', async () => {
    const links = await toStep2();
    fireEvent.click(screen.getByLabelText('Allow Open invoices'));
    expect(screen.queryByLabelText('Allow Late invoices')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await vi.waitFor(() => expect(links.request).toHaveBeenCalledWith(expect.objectContaining({ dataScope: 'selected', operations: ['open_invoices'] })));
  });
});

describe('Link approval view with queries', () => {
  it('shows each picked item with its kind, description and what a query reads', async () => {
    const links = fakeLinksClient({
      getRevision: vi.fn(async () =>
        revisionView({
          dataScope: {
            mode: 'selected',
            totalOperations: 6,
            operations: [
              { key: 'open_invoices', displayName: 'Open invoices', kind: 'approvedQuery', kindLabel: 'Query', description: 'Unpaid invoices of a vendor', readsFrom: ['dbo.invoices', 'dbo.vendors'] },
              { key: 'read.vendors', displayName: 'Read vendors', kind: 'readTable', kindLabel: 'Table', description: '', readsFrom: null },
            ],
          },
        }),
      ),
    });
    renderHub(<LinkApprovalDialog revisionId={LINK_REV_PENDING} onClose={vi.fn()} onDecided={vi.fn()} />, { clients: { projectLinksClient: links } });
    const item = await screen.findByTestId('scope-item-open_invoices');
    expect(item).toHaveTextContent('Open invoices');
    expect(item).toHaveTextContent('(Query)');
    expect(item).toHaveTextContent('Unpaid invoices of a vendor');
    expect(item).toHaveTextContent('Reads: dbo.invoices, dbo.vendors');
    expect(screen.getByTestId('scope-item-read.vendors')).not.toHaveTextContent('Reads:');
  });
});
