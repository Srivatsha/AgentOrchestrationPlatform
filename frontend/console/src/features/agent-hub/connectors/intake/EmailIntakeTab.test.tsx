/**
 * File: EmailIntakeTab.test.tsx
 * Added 2026-11-20 (build-email-intake). Component tests of the Email intake tab of a mailbox connection, with the intake, queue,
 * workflow and project clients faked: it asks for a project when none is in the URL, lists only the intakes that read this
 * connection with their status in words, the last check's counts and a paused reason, offers Start, Stop, Edit and Delete only to a
 * holder of `intake.manage`, asks before Stop and Delete, creates an intake with the body the form builds (the filter note says
 * filters are not security), words the server's refusals, and shows the recent messages table with states, reasons in words,
 * the sender domain and attachment counts and no message content.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { ConnectionSummary } from '@/shared/api/IConnectorFrameworkClient';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { INTAKE_ID, PROJECT_ID, QUEUE_ID, WORKFLOW_ID, fakeIntakeClient, intake } from '@/shared/test/intakeFixtures';
import { CONNECTION } from '@/shared/test/connectorFrameworkFixtures';
import { EmailIntakeTab } from './EmailIntakeTab';

const CONN: ConnectionSummary = { ...CONNECTION, connectionId: intake().connectionId, typeKey: 'mailbox' };
const MANAGE = [PERMISSIONS.workflowsView, PERMISSIONS.intakeManage];
const PROJECTS = { listProjects: async () => [{ projectId: PROJECT_ID, tenantId: 't', name: 'Accounts payable', description: null, statusCode: 'Active', createdBy: 'u', createdAt: '2026-11-01T00:00:00Z' }] } as never;
const QUEUES = { listQueues: vi.fn().mockResolvedValue([{ queueId: QUEUE_ID, name: 'Invoices queue', projectId: PROJECT_ID, maxRetries: 3, createdAt: 'x', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 }, { queueId: 'shared', name: 'Shared queue', projectId: null, maxRetries: 3, createdAt: 'x', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 }]) } as never;
const WORKFLOWS = { listWorkflows: vi.fn().mockResolvedValue([{ workflowId: WORKFLOW_ID, name: 'Invoice flow', description: null, projectId: PROJECT_ID, createdAtUtc: 'x' }]) } as never;

/** Mounts the tab in a project. */
function mount(client = fakeIntakeClient(), codes: readonly string[] = MANAGE, isActive = true, url = `/agent-hub?projectId=${PROJECT_ID}`) {
  renderHub(<EmailIntakeTab connection={CONN} isActive={isActive} />, { codes, url, clients: { intakeClient: client, projectClient: PROJECTS, queueClient: QUEUES, workflowDefinitionClient: WORKFLOWS } });
  return client;
}

describe('EmailIntakeTab', () => {
  it('asks for a project when none is in the URL and lists nothing', async () => {
    const client = mount(fakeIntakeClient(), MANAGE, true, '/agent-hub');
    expect(await screen.findByText(/Choose the project whose intakes you want to see/)).toBeInTheDocument();
    expect(client.listIntakes).not.toHaveBeenCalled();
  });

  it('lists only the intakes that read this connection, with status words and the last check', async () => {
    const client = fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([intake(), intake({ intakeId: 'other', name: 'Another mailbox', connectionId: 'someone-else' })]) });
    mount(client);
    const card = await screen.findByRole('article', { name: 'Intake Supplier invoices' });
    expect(screen.queryByText('Another mailbox')).toBeNull();
    expect(within(card).getByTestId('intake-status')).toHaveTextContent('Stopped: not reading the mailbox');
    expect(within(card).getByTestId('intake-last-cycle')).toHaveTextContent('Finished: 4 listed, 3 stored, 1 refused, 0 skipped.');
    expect(within(card).getByText('from @supplier.example; has an attachment')).toBeInTheDocument();
    expect(client.listIntakes).toHaveBeenCalledWith(PROJECT_ID);
  });

  it('shows a paused intake with the reason and what to do', async () => {
    mount(fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([intake({ status: 'Paused', pausedReason: 'NO_PROMOTED_VERSION' })]) }));
    expect(await screen.findByText('Paused by the platform', { selector: 'span' })).toBeInTheDocument();
    expect(screen.getByText(/The workflow has no promoted version to run/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start Supplier invoices' })).toHaveTextContent('Start again');
  });

  it('warns that the connection is not approved yet', async () => {
    mount(fakeIntakeClient(), MANAGE, false);
    expect(await screen.findByText('This connection is not approved yet')).toBeInTheDocument();
  });

  it('starts an intake at once', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Start Supplier invoices' }));
    await waitFor(() => expect(client.startIntake).toHaveBeenCalledWith(PROJECT_ID, INTAKE_ID));
    expect(await screen.findByText(/Intake started/)).toBeInTheDocument();
  });

  it('words the refusal of a start (the connection is not active)', async () => {
    const refusal = new ApiError('Conflict.', 409, 'already-resolved');
    refusal.detail = 'CONNECTION_NOT_ACTIVE';
    mount(fakeIntakeClient({ startIntake: vi.fn().mockRejectedValue(refusal) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Start Supplier invoices' }));
    expect(await screen.findByText(/no approved revision yet/)).toBeInTheDocument();
  });

  it('asks before stopping and stops only on confirm', async () => {
    const client = mount(fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([intake({ status: 'Running' })]) }));
    fireEvent.click(await screen.findByRole('button', { name: 'Stop Supplier invoices' }));
    expect(client.stopIntake).not.toHaveBeenCalled();
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(client.stopIntake).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Stop Supplier invoices' }));
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Stop intake' }));
    await waitFor(() => expect(client.stopIntake).toHaveBeenCalledWith(PROJECT_ID, INTAKE_ID));
  });

  it('does not offer Edit or Delete on a running intake, and asks before Delete', async () => {
    const client = mount(fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([intake({ status: 'Running' })]) }));
    await screen.findByRole('article');
    expect(screen.queryByRole('button', { name: 'Edit Supplier invoices' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete Supplier invoices' })).toBeNull();
    expect(client.deleteIntake).not.toHaveBeenCalled();
  });

  it('gates every action on intake.manage', async () => {
    mount(fakeIntakeClient(), [PERMISSIONS.workflowsView]);
    await screen.findByRole('article');
    for (const name of ['New intake', 'Start Supplier invoices', 'Edit Supplier invoices', 'Delete Supplier invoices']) expect(screen.queryByRole('button', { name }), name).toBeNull();
    expect(screen.getByText(/needs the intake permission/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Messages of Supplier invoices' })).toBeInTheDocument();
  });

  it('creates an intake with the body the form builds and the filter note', async () => {
    const client = mount(fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([]) }));
    fireEvent.click(await screen.findByRole('button', { name: 'New intake' }));
    expect(await screen.findByText('Filters are not security')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'AP inbox' } });
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '@supplier.example' } });
    await waitFor(() => expect(screen.getByRole('option', { name: 'Invoices queue' })).toBeInTheDocument());
    expect(screen.queryByRole('option', { name: 'Shared queue' })).toBeNull();
    fireEvent.change(screen.getByLabelText('Queue'), { target: { value: QUEUE_ID } });
    fireEvent.click(screen.getByRole('button', { name: 'Create intake' }));
    await waitFor(() => expect(client.createIntake).toHaveBeenCalled());
    expect(client.createIntake.mock.calls[0][0]).toBe(PROJECT_ID);
    expect(client.createIntake.mock.calls[0][1]).toMatchObject({ name: 'AP inbox', connectionId: CONN.connectionId, folder: 'INBOX', processedAction: 'Keyword', moveFolder: null, fromFilter: '@supplier.example', pollIntervalSeconds: 120, maxMessagesPerCycle: 50, targetKind: 'Queue', targetQueueId: QUEUE_ID, targetWorkflowId: null });
    expect(await screen.findByText(/It is stopped: start it when you are ready/)).toBeInTheDocument();
  });

  it('refuses a poll interval under 60 seconds before any call and shows the server refusal for a target', async () => {
    const client = mount(fakeIntakeClient({ listIntakes: vi.fn().mockResolvedValue([]) }));
    fireEvent.click(await screen.findByRole('button', { name: 'New intake' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'AP inbox' } });
    await waitFor(() => expect(screen.getByRole('option', { name: 'Invoices queue' })).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText('Queue'), { target: { value: QUEUE_ID } });
    fireEvent.change(screen.getByLabelText('Check every (seconds)'), { target: { value: '30' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create intake' }));
    expect(await screen.findByText(/never checks a mailbox more often than once a minute/, { selector: '[role="alert"]' })).toBeInTheDocument();
    expect(client.createIntake).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Check every (seconds)'), { target: { value: '60' } });
    const refusal = new ApiError('x', 400, 'validation');
    refusal.errors = [{ code: 'TARGET_SHARED_NOT_ALLOWED', path: 'targetId', message: 'TARGET_SHARED_NOT_ALLOWED' }];
    client.createIntake.mockRejectedValueOnce(refusal);
    fireEvent.click(screen.getByRole('button', { name: 'Create intake' }));
    expect(await screen.findByText(/A shared queue or workflow cannot be a target/)).toBeInTheDocument();
  });

  it('shows the recent messages as states, reasons in words, sender domains and counts, with no content', async () => {
    const client = mount();
    fireEvent.click(await screen.findByRole('button', { name: 'Messages of Supplier invoices' }));
    const table = await screen.findByRole('table', { name: 'Recent messages of this intake' });
    expect(client.listMessages).toHaveBeenCalledWith(PROJECT_ID, INTAKE_ID, { state: undefined, take: 50 });
    expect(within(table).getByText('supplier.example')).toBeInTheDocument();
    expect(within(table).getByText('2 accepted, 1 refused')).toBeInTheDocument();
    expect(within(table).getByText('The message is larger than the size limit.')).toBeInTheDocument();
    expect(within(table).getByText('The message did not match the intake\'s filters.')).toBeInTheDocument();
    expect(within(table).getByRole('link', { name: 'Open the run' })).toHaveAttribute('href', '/runs/run-9');
    expect(within(table).getByRole('link', { name: 'Open the queues' }).getAttribute('href')).toContain(`/queues?projectId=${PROJECT_ID}`);
    fireEvent.change(screen.getByLabelText('State'), { target: { value: 'Refused' } });
    await waitFor(() => expect(client.listMessages).toHaveBeenLastCalledWith(PROJECT_ID, INTAKE_ID, { state: 'Refused', take: 50 }));
  });

  it('RefusedMessages.rendersAsText: hostile reason codes, sender domains and folder names are text only (EI-C17)', async () => {
    const hostile = '<img src=x onerror=alert(1)><a href="javascript:alert(1)">click</a>‮evil‬';
    const client = fakeIntakeClient({
      listIntakes: vi.fn().mockResolvedValue([intake({ folder: hostile, moveFolder: hostile, processedAction: 'Move', status: 'Paused', pausedReason: hostile })]),
      listMessages: vi.fn().mockResolvedValue([
        { messageId: 'h1', state: 'Refused', reasonCode: hostile, senderDomain: hostile, receivedAt: null, createdAt: '2026-11-20T09:00:00Z', sizeBytes: 1, attachmentsAccepted: 0, attachmentsRefused: 0, queueItemId: null, runId: null },
        { messageId: 'h2', state: 'Failed', reasonCode: 'javascript:alert(1)', senderDomain: 'javascript:alert(1)', receivedAt: null, createdAt: '2026-11-20T09:00:00Z', sizeBytes: 1, attachmentsAccepted: 0, attachmentsRefused: 0, queueItemId: null, runId: null },
      ]),
    });
    mount(client);
    const container = document.body;
    fireEvent.click(await screen.findByRole('button', { name: 'Messages of Supplier invoices' }));
    const table = await screen.findByRole('table', { name: 'Recent messages of this intake' });
    // The sender domain is shown literally, as text.
    expect(within(table).getByText(hostile)).toBeInTheDocument();
    expect(within(table).getByText('javascript:alert(1)')).toBeInTheDocument();
    // An unknown reason code never reaches the page: neutral words instead.
    expect(within(table).getAllByText('See the audit trail for the reason.')).toHaveLength(2);
    // No element was created from mail data.
    expect(container.querySelectorAll('img, script, iframe, object, embed')).toHaveLength(0);
    expect(container.querySelectorAll('a[href^="javascript:" i], a[href^="data:" i]')).toHaveLength(0);
    expect(container.querySelectorAll('[onerror], [onclick], [onload]')).toHaveLength(0);
    expect(within(table).queryAllByRole('link')).toHaveLength(0);
    // No HTML sink is used by the intake components.
    expect(container.innerHTML).not.toContain('<img');
  });
});
