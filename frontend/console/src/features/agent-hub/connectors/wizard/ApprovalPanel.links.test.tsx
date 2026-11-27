/**
 * File: ApprovalPanel.links.test.tsx
 * Added 2026-11-26 (build-project-connections A8). The connection approval panel's credential line shows where the submitted login comes from
 * ("Project login of <project>") and, when the revision changes the login, how many project links use the current login and will stop until
 * re-linked; both lines are absent when the server sends none.
 */
import { screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { CONN_ID, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { fakeWizardClient, submissionView } from '@/shared/test/connectionWizardFixtures';
import { ApprovalPanel } from './ApprovalPanel';

/** Mounts the panel with the given extra credential members. */
function mount(extra: Record<string, unknown>) {
  const base = submissionView();
  const view = { ...base, credential: { ...base.credential, ...extra } };
  const client = fakeWizardClient({ getLatestSubmission: vi.fn().mockResolvedValue(view) });
  renderFramework(<ApprovalPanel connectionId={CONN_ID} />, { codes: [PERMISSIONS.agentsView, PERMISSIONS.connectorsPublish], clients: { connectionWizardClient: client } });
}

describe('ApprovalPanel credential line with project links', () => {
  it('shows the login origin and the project links that will stop', async () => {
    mount({ loginOrigin: 'Project login of Accounts Payable', projectLinksAffected: 2, projectLinksText: '2 project links use the current login and will stop until re-linked.' });
    expect(await screen.findByTestId('credential-login-origin')).toHaveTextContent('Project login of Accounts Payable');
    expect(screen.getByTestId('credential-project-links')).toHaveTextContent('2 project links use the current login and will stop until re-linked.');
  });

  it('shows neither line when the server sends none', async () => {
    mount({});
    await screen.findByTestId('credential-line');
    expect(screen.queryByTestId('credential-login-origin')).toBeNull();
    expect(screen.queryByTestId('credential-project-links')).toBeNull();
  });
});
