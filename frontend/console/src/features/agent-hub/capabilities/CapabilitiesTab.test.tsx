/**
 * File: CapabilitiesTab.test.tsx
 * Added 2026-12-02 (build-capabilities-17d). Tests the Capabilities and tools tab with the client interfaces faked: it draws from the server's
 * capability list (an invented capability with invented actions renders, so nothing is hard-coded), shows read and write actions apart, shows the
 * second-person notice when an action changes data or a login is set, marks a turned-off action, greys out a capability that is not available
 * with its reason, lists refusals under their row, offers Replace only on older style tools, and hands a replace to the page in ONE call that
 * saves and publishes nothing.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { AgentCapability } from '@/shared/api/ICapabilityTypesClient';
import { toolVersion, renderHub } from '@/shared/test/agentHubFixtures';
import { CONN_BROWSER, CONN_SQL, capabilityClients, capabilityTypes, declared, fakeCapabilityClient, inventedCapability } from '@/shared/test/capabilityFixtures';
import { CapabilitiesTab, olderStyleOf, type CapabilitiesTabProps, type PinnedTool } from './CapabilitiesTab';

/** A tab with real state, so Add, Edit and Remove can be seen working. */
function Harness({ initial, ...rest }: { initial: AgentCapability[] } & Partial<CapabilitiesTabProps>) {
  const [caps, setCaps] = useState(initial);
  return <CapabilitiesTab capabilities={caps} onChange={setCaps} readOnly={false} agentProjectId="p1" tools={[]} onReplaceTool={vi.fn()} serverErrors={[]} {...rest} />;
}

const rowOf = (key: string) => screen.getByTestId(`capability-row-${key}`);

describe('CapabilitiesTab: reading the server list', () => {
  it('draws the table from the capability list, naming connections and actions', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'read_text', 'click'] }), declared({ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe', 'read_table'] }), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] })]} />, { clients: capabilityClients() });
    const table = await screen.findByTestId('capabilities-table');
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Capability', 'Connection', 'Actions', 'Change']);
    await waitFor(() => expect(rowOf('webby')).toHaveTextContent('Vendor Portal'));
    expect(rowOf('webby')).toHaveTextContent('Browser');
    expect(rowOf('webby')).toHaveTextContent('Open and navigate, Read page text');
    expect(rowOf('datastore')).toHaveTextContent('DemoLab ERP');
    expect(rowOf('datastore')).toHaveTextContent('Describe, Read table');
    expect(rowOf('maths')).toHaveTextContent('No connection');
    expect(within(rowOf('maths')).queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
  });

  it('draws a capability and actions only the server knows about (nothing is hard-coded)', async () => {
    const types = [...capabilityTypes(), inventedCapability()];
    renderHub(<Harness initial={[declared({ capabilityKey: 'zeta', connectionId: 'z1', allowedOperations: ['frobnicate', 'defrobnicate'] })]} />, { clients: capabilityClients({ capabilityTypesClient: fakeCapabilityClient(types) }) });
    await screen.findByTestId('capabilities-table');
    expect(rowOf('zeta')).toHaveTextContent('Zeta machine');
    expect(rowOf('zeta')).toHaveTextContent('Frobnicate');
    expect(within(rowOf('zeta')).getByTestId('write-actions')).toHaveTextContent('Defrobnicate');
  });

  it('shows read and write actions apart: only actions that change data are in the write style', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'click', 'type_into'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(within(rowOf('webby')).getByTestId('write-actions')).toHaveTextContent('Click, Type');
    expect(within(rowOf('webby')).getByTestId('write-actions')).not.toHaveTextContent('Open and navigate');
  });

  it('says a second person must publish when an action changes data, and not otherwise', async () => {
    const { unmount } = renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'click', 'type_into'] })]} />, { clients: capabilityClients() });
    expect(await screen.findByTestId('second-person-notice')).toHaveTextContent('Click and Type change data. A second person must publish this version.');
    unmount();
    renderHub(<Harness initial={[declared()]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(screen.queryByTestId('second-person-notice')).not.toBeInTheDocument();
  });

  it('counts a stored login as a reason, and names it in the row', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate'], secureTextAssetName: 'Portal login' })]} />, { clients: capabilityClients() });
    expect(await screen.findByTestId('second-person-notice')).toHaveTextContent('Sign in changes data. A second person must publish this version.');
    expect(rowOf('webby')).toHaveTextContent('Sign in with "Portal login"');
  });

  it('marks a turned-off action a version already holds', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'upload_file'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(rowOf('webby')).toHaveTextContent('Upload a file (turned off)');
  });

  it('greys out a capability that is not available, with the reason, and an unknown one too', async () => {
    renderHub(<Harness initial={[declared({ capabilityKey: 'green_screen', connectionId: 'x', allowedOperations: ['send_keys'] }), declared({ capabilityKey: 'vanished', connectionId: null, allowedOperations: ['q'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(rowOf('green_screen')).toHaveAttribute('data-unavailable', 'true');
    expect(within(rowOf('green_screen')).getByTestId('unavailable-reason')).toHaveTextContent('Not available on this platform yet');
    expect(within(rowOf('green_screen')).queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
    expect(rowOf('vanished')).toHaveTextContent('Unknown capability');
    expect(within(rowOf('vanished')).getByTestId('unavailable-reason')).toHaveTextContent('does not offer');
  });

  it('says so when the connection is no longer there', async () => {
    renderHub(<Harness initial={[declared({ connectionId: 'ffffffff-0000-0000-0000-000000000000' })]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    await waitFor(() => expect(rowOf('webby')).toHaveTextContent('A connection that is no longer available'));
  });

  it('shows a no-permission note, not an empty table, when the list cannot be read', async () => {
    const capabilityTypesClient = { listTypes: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) };
    renderHub(<Harness initial={[declared()]} />, { clients: capabilityClients({ capabilityTypesClient }) });
    expect(await screen.findByText(/You do not have permission to view the capability list/)).toBeInTheDocument();
    expect(screen.queryByTestId('capabilities-table')).not.toBeInTheDocument();
  });
});

describe('CapabilitiesTab: editing the working copy', () => {
  it('adds a capability through the dialog, edits it and removes it', async () => {
    renderHub(<Harness initial={[]} />, { clients: capabilityClients() });
    expect(await screen.findByText(/No capabilities yet/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add capability' }));
    fireEvent.change(await screen.findByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(await screen.findByTestId('capabilities-table')).toBeInTheDocument();
    expect(rowOf('webby')).toHaveTextContent('Vendor Portal');

    fireEvent.click(screen.getByRole('button', { name: 'Edit Browser' }));
    expect(screen.getByRole('dialog', { name: 'Edit capability' })).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText(/^Click/));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(rowOf('webby')).toHaveTextContent('Click');

    fireEvent.click(screen.getByRole('button', { name: 'Remove Browser' }));
    expect(screen.queryByTestId('capabilities-table')).not.toBeInTheDocument();
  });

  it('disables Add capability once every available capability is on the agent', async () => {
    const all = [declared(), declared({ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe'] }), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] })];
    renderHub(<Harness initial={all} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(screen.getByRole('button', { name: 'Add capability' })).toBeDisabled();
  });

  it('is read-only on a version that cannot be edited: no Add, Edit, Remove or Replace', async () => {
    const tool: PinnedTool = { versionId: 'tv1', label: 'Read PO v1', definition: toolVersion({ connectionId: CONN_SQL }) };
    renderHub(<Harness initial={[declared()]} readOnly tools={[tool]} />, { clients: capabilityClients() });
    await screen.findByTestId('capabilities-table');
    expect(screen.queryByRole('button', { name: 'Add capability' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Edit|^Remove/ })).not.toBeInTheDocument();
    await screen.findByText('Older style');
    expect(screen.queryByRole('button', { name: /Replace/ })).not.toBeInTheDocument();
  });

  it('lists refusals from the last save under their row, by field', async () => {
    const errors = [
      { code: 'CAPABILITY_CONNECTION_INACTIVE', path: 'capabilities[0].connectionId', message: 'server words' },
      { code: 'CAPABILITY_BRAND_NEW_CODE', path: 'capabilities[0].allowedOperations', message: 'The server says: nope.' },
      { code: 'CAPABILITY_DUPLICATE', path: 'capabilities[3].capabilityKey', message: 'another row' },
    ];
    renderHub(<Harness initial={[declared()]} serverErrors={errors} />, { clients: capabilityClients() });
    const list = await screen.findByTestId('capability-errors-webby');
    expect(list).toHaveTextContent('Connection: That connection is archived or not approved yet. Choose an approved connection.');
    // A code the Console has no sentence for shows the server's own message.
    expect(list).toHaveTextContent('Actions: The server says: nope.');
    expect(list).not.toHaveTextContent('another row');
    // Editing the row shows them again beside their fields.
    fireEvent.click(screen.getByRole('button', { name: 'Edit Browser' }));
    expect(within(screen.getByTestId('refusal-connection')).getByText(/archived or not approved/)).toBeInTheDocument();
  });
});

describe('CapabilitiesTab: replace with a capability', () => {
  const sqlTool: PinnedTool = { versionId: 'tv-sql', label: 'Read PO header v2', definition: toolVersion({ toolVersionId: 'tv-sql', connectionId: CONN_SQL, definitionOperationKey: 'read_table', isDefinitionBacked: true }) };
  const httpTool: PinnedTool = { versionId: 'tv-http', label: 'Post to mock ERP v1', definition: toolVersion({ toolVersionId: 'tv-http' }) };

  it('marks only a tool on a connection a capability covers as older style', async () => {
    renderHub(<Harness initial={[]} tools={[sqlTool, httpTool]} />, { clients: capabilityClients() });
    const list = await screen.findByTestId('capability-tools');
    await within(list).findByText('Older style');
    expect(within(list).getAllByText('Older style')).toHaveLength(1);
    expect(within(list).getByRole('button', { name: 'Replace Read PO header v2 with a capability' })).toBeInTheDocument();
    expect(within(list).queryByRole('button', { name: /Replace Post to mock ERP/ })).not.toBeInTheDocument();
  });

  it('pre-fills the dialog from the tool, and hands the capability and the tool to the page in one call when added', async () => {
    const onReplaceTool = vi.fn();
    const onChange = vi.fn();
    renderHub(<Harness initial={[]} tools={[sqlTool]} onReplaceTool={onReplaceTool} onChange={onChange} />, { clients: capabilityClients() });
    fireEvent.click(await screen.findByRole('button', { name: 'Replace Read PO header v2 with a capability' }));
    const dialog = await screen.findByRole('dialog', { name: 'Replace with a capability' });
    expect(within(dialog).getByTestId('replace-note')).toHaveTextContent('Nothing is saved or published until you save the draft');
    expect(within(dialog).getByLabelText('Capability')).toHaveValue('datastore');
    expect(within(dialog).getByLabelText(/^Connection/)).toHaveValue(CONN_SQL);
    expect(within(dialog).getByLabelText('Describe')).toBeChecked();
    expect(within(dialog).getByLabelText('Read table')).toBeChecked();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Replace' }));
    expect(onReplaceTool).toHaveBeenCalledWith('tv-sql', { capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe', 'read_table'], secureTextAssetName: null });
    // The tab itself never edits the capability list for a replace: the page does it together with removing the tool.
    expect(onChange).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('leaves the draft alone when the dialog is cancelled', async () => {
    const onReplaceTool = vi.fn();
    renderHub(<Harness initial={[]} tools={[sqlTool]} onReplaceTool={onReplaceTool} />, { clients: capabilityClients() });
    fireEvent.click(await screen.findByRole('button', { name: /^Replace Read PO/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(onReplaceTool).not.toHaveBeenCalled();
  });
});

describe('olderStyleOf', () => {
  it('needs a connection whose engine an available capability covers', () => {
    const types = capabilityTypes();
    const conn = { connectionId: CONN_SQL, name: 'x', engine: 'Relational', isUsable: true, credentialTargetType: null, credentialScopeName: null };
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion({ connectionId: CONN_SQL }) }, types, [conn])?.type.key).toBe('datastore');
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion() }, types, [conn])).toBeNull();
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion({ connectionId: CONN_SQL }) }, types, [{ ...conn, engine: 'Terminal' }])).toBeNull();
    expect(olderStyleOf({ versionId: 'a', label: 'a' }, types, [conn])).toBeNull();
  });
});
