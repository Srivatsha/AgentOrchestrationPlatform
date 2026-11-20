/**
 * File: ApprovalPanel.relational.test.tsx
 * Added 2026-11-19 (build-connection-wizard part B). Proves the approver sees a SQL Server connection's details in plain words
 * and that a notable change is not missed: the query cost limit turned Off (or set to Custom) and a trusted server certificate
 * are highlighted with a word and an explanation above the table, ordinary changes are not, and booleans read Yes or No.
 */
import { screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel } from './ApprovalPanel';

/** Mounts the panel with the given revision changes. */
function mount(revision: { field: string; before: string | null; after: string | null }[], credential = { scope: 'orders-sql', host: 'db.example.com:1433', hostStatus: 'listed', text: 'Credential orders-sql will be sent to db.example.com:1433: on the allowed list.' }) {
  const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ revision, credential })) });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: client } });
}

describe('ApprovalPanel with SQL Server details', () => {
  it('lists the relational details and the credential line with host and port', async () => {
    mount([
      { field: 'server', before: null, after: 'db.example.com' },
      { field: 'port', before: null, after: '1433' },
      { field: 'database', before: null, after: 'orders' },
      { field: 'encryptMode', before: null, after: 'Mandatory' },
      { field: 'readIntent', before: null, after: 'True' },
      { field: 'costGuardMode', before: null, after: 'Default' },
    ]);
    const settings = await screen.findByTestId('revision-diff');
    for (const label of ['Server', 'Port', 'Database', 'Encryption', 'Read from a read-only replica', 'Query cost limit']) expect(within(settings).getByText(label)).toBeInTheDocument();
    expect(within(settings).getByText('db.example.com')).toBeInTheDocument();
    expect(within(settings).getByText('Yes')).toBeInTheDocument();
    expect(screen.queryByTestId('notable-changes')).toBeNull();
    expect(screen.getByTestId('credential-line')).toHaveTextContent('db.example.com:1433');
  });

  it('highlights a cost limit turned Off as a notable change, with a word and an explanation', async () => {
    mount([{ field: 'costGuardMode', before: 'Default', after: 'Off' }]);
    const notable = await screen.findByTestId('notable-changes');
    expect(within(notable).getByText(/turned Off: the platform will no longer refuse very expensive queries/)).toBeInTheDocument();
    const row = within(screen.getByTestId('revision-diff')).getByText('Query cost limit').closest('tr')!;
    expect(row).toHaveAttribute('data-notable', 'true');
    expect(row).toHaveTextContent('(notable)');
    expect(row).toHaveTextContent('Off (no limit)');
  });

  it('highlights a custom limit and a trusted certificate, but not an ordinary change', async () => {
    mount([
      { field: 'costGuardMode', before: 'Default', after: 'Custom' },
      { field: 'costGuardLimit', before: null, after: '500' },
      { field: 'trustServerCertificate', before: 'False', after: 'True' },
      { field: 'database', before: 'a', after: 'b' },
    ]);
    const notable = await screen.findByTestId('notable-changes');
    expect(within(notable).getAllByRole('listitem')).toHaveLength(2);
    const table = screen.getByTestId('revision-diff');
    expect(within(table).getByText('Database').closest('tr')).not.toHaveAttribute('data-notable');
    expect(within(table).getByText('Custom cost limit').closest('tr')).not.toHaveAttribute('data-notable');
  });
});
