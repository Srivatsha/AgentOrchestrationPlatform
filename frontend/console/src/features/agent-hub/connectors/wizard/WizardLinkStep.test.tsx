/**
 * File: WizardLinkStep.test.tsx
 * Added 2026-12-02 (build-simple-approvals). Proves the optional "Link to a project" part of the wizard's Review step: it is off by default (Submit
 * sends no link); ticking it reads the projects, then the project's choices; Submit waits until the project and login are chosen; Submit sends
 * `{ projectId, credentialAssetId, dataScope, operations }` with the connection; a selected scope sends its ticked keys; and a link refusal code
 * (PROJECT_ADMIN_REQUIRED) is shown in plain words with the wizard still open.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ApiError } from '@/shared/api/errors';
import type { IProjectClient } from '@/shared/api/IProjectClient';
import { CONNECTION, CONNECTION_DETAIL, CONN_ID, fakeConnectionsClient, fakeDefinitionsClient, renderFramework, versionRecord } from '@/shared/test/connectorFrameworkFixtures';
import { SQL_CARD, fakeWizardClient } from '@/shared/test/connectionWizardFixtures';
import { LINK_ASSET_AP, LINK_PROJECT_AP, fakeLinksClient } from '@/shared/test/projectLinksFixtures';
import { ConnectorsHub } from '../ConnectorsHub';
import { linkRefusalWords } from './WizardLinkSection';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.connectorsManage];
const URL = `/agent-hub?section=connections&connection=${CONN_ID}`;
const REAL = JSON.stringify({ manifestVersion: 1, engine: 'Relational', operations: [{ key: 'read_orders', displayName: 'Read orders', kind: 'readTable', object: { schema: 'dbo', name: 'orders' } }] });
const PROJECTS = { listProjects: vi.fn().mockResolvedValue([{ projectId: LINK_PROJECT_AP.id, name: LINK_PROJECT_AP.name, statusCode: 'Active' }]) } as unknown as IProjectClient;

/** Mounts the hub on a SQL draft, continues setup and goes to Review. */
async function mountAtReview(wizardOver: Parameters<typeof fakeWizardClient>[0] = {}) {
  const connections = fakeConnectionsClient({ getConnection: vi.fn().mockResolvedValue({ connection: { ...CONNECTION, typeKey: 'sql-server', definitionOwned: true, target: 'db.example.com:1433', name: 'Orders DB' }, revisions: CONNECTION_DETAIL.revisions }) });
  const wizard = fakeWizardClient({ listTypes: vi.fn().mockResolvedValue([SQL_CARD]), ...wizardOver });
  const definitions = fakeDefinitionsClient({ getVersion: vi.fn().mockResolvedValue(versionRecord({ engine: 'Relational', provider: 'SqlServer', manifestJson: REAL })) });
  const links = fakeLinksClient();
  renderFramework(<ConnectorsHub />, { codes: MANAGE, url: URL, clients: { connectionsClient: connections, connectionWizardClient: wizard, connectorDefinitionsClient: definitions, projectClient: PROJECTS, projectLinksClient: links as never } });
  fireEvent.click(await screen.findByRole('button', { name: 'Continue setup' }));
  await screen.findByTestId('tables-panel');
  fireEvent.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByTestId('review-step');
  return { wizard, links };
}

describe('Wizard Review: Link to a project', () => {
  it('is off by default and submits without a link', async () => {
    const { wizard } = await mountAtReview();
    const section = screen.getByTestId('wizard-link-section');
    expect(within(section).getByRole('checkbox')).not.toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledWith(CONN_ID));
  });

  it('holds Submit back until the project and login are chosen, then sends the link', async () => {
    const { wizard, links } = await mountAtReview();
    fireEvent.click(within(screen.getByTestId('wizard-link-section')).getByRole('checkbox'));
    const project = await screen.findByLabelText('Project');
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeDisabled();
    expect(screen.getByTestId('link-incomplete-message')).toBeInTheDocument();
    fireEvent.change(project, { target: { value: LINK_PROJECT_AP.id } });
    await waitFor(() => expect(links.getChoices).toHaveBeenCalledWith(CONN_ID, LINK_PROJECT_AP.id));
    fireEvent.change(await screen.findByLabelText('How this project signs in'), { target: { value: LINK_ASSET_AP } });
    expect(screen.getByTestId('wizard-link-kind-line')).toHaveTextContent('Only SQL login logins are offered');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledWith(CONN_ID, { projectId: LINK_PROJECT_AP.id, credentialAssetId: LINK_ASSET_AP, dataScope: 'all', operations: [] }));
    expect(await screen.findByText('The project link you chose is approved in the same step.')).toBeInTheDocument();
  });

  it('sends the ticked items for a selected data scope', async () => {
    const { wizard } = await mountAtReview();
    fireEvent.click(within(screen.getByTestId('wizard-link-section')).getByRole('checkbox'));
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_AP.id } });
    fireEvent.change(await screen.findByLabelText('How this project signs in'), { target: { value: LINK_ASSET_AP } });
    fireEvent.click(await screen.findByLabelText('Only what I pick'));
    expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeDisabled();
    fireEvent.click(screen.getByLabelText(/Read vendors/));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => expect(wizard.submit).toHaveBeenCalledWith(CONN_ID, { projectId: LINK_PROJECT_AP.id, credentialAssetId: LINK_ASSET_AP, dataScope: 'selected', operations: ['read.vendors'] }));
  });

  it('words a link refusal and stays on Review', async () => {
    await mountAtReview({ submit: vi.fn().mockRejectedValue(new ApiError('Forbidden', 403, 'forbidden', 'PROJECT_ADMIN_REQUIRED')) });
    fireEvent.click(within(screen.getByTestId('wizard-link-section')).getByRole('checkbox'));
    fireEvent.change(await screen.findByLabelText('Project'), { target: { value: LINK_PROJECT_AP.id } });
    fireEvent.change(await screen.findByLabelText('How this project signs in'), { target: { value: LINK_ASSET_AP } });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Submit for approval' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    expect(await screen.findByText(/Only an admin of that project can link a connection to it/)).toBeInTheDocument();
    expect(screen.getByTestId('review-step')).toBeInTheDocument();
  });
});

describe('linkRefusalWords', () => {
  it('words each known code and ignores others', () => {
    expect(linkRefusalWords(new ApiError('x', 400, 'validation', 'LOGIN_REQUIRED'))).toMatch(/needs a login/);
    expect(linkRefusalWords(new ApiError('x', 429, 'unknown', 'LINK_RATE_LIMITED'))).toMatch(/Too many link requests/);
    expect(linkRefusalWords(new ApiError('x', 409, 'already-resolved', 'SUBMISSION_ALREADY_PENDING'))).toBeNull();
    expect(linkRefusalWords(new Error('boom'))).toBeNull();
  });
});
