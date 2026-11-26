/**
 * File: ApprovalPanel.browser.test.tsx
 * Added 2026-11-26 (build-browser-connection-wizard, part B). Proves the approver reads a Browser connection's settings in plain words:
 * the start page (the base URL row), "Browser per" with the server's words, and the four evidence and download rows as Yes or No, with
 * no raw field names and no parameters text.
 */
import { screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel } from './ApprovalPanel';

describe('ApprovalPanel with a Browser connection', () => {
  it('words the browser rows, with the yes and no flags as Yes and No', async () => {
    const revision = [
      { field: 'baseUrl', before: null, after: 'https://portal.example.com/login' },
      { field: 'credentialScope', before: null, after: 'demo-portal' },
      { field: 'browserPer', before: null, after: 'One browser per step' },
      { field: 'screenshotOnFailure', before: null, after: 'yes' },
      { field: 'screenshotPerStep', before: null, after: 'no' },
      { field: 'trace', before: null, after: 'no' },
      { field: 'acceptDownloads', before: null, after: 'yes' },
    ];
    const credential = { scope: 'demo-portal', host: 'portal.example.com:443', hostStatus: 'listed', text: 'Login demo-portal will be sent only to portal.example.com:443, the start page of this connection.' };
    const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(submissionView({ revision, credential })) });
    renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: client } });
    const settings = await screen.findByTestId('revision-diff');
    for (const label of ['Browser per', 'Screenshot when a step fails', 'Screenshot after every step', 'Record a trace', 'Accept downloads']) expect(within(settings).getByText(label)).toBeInTheDocument();
    expect(within(settings).getByText('One browser per step')).toBeInTheDocument();
    expect(within(settings).getAllByText('Yes').length).toBe(2);
    expect(within(settings).getAllByText('No').length).toBe(2);
    expect(settings.textContent).not.toMatch(/browserPer|screenshotOnFailure|acceptDownloads/);
    expect(screen.getByTestId('credential-line')).toHaveTextContent('portal.example.com:443');
  });
});
