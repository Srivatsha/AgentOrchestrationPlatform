/**
 * File: CapabilitiesTab.test.tsx
 * Added 2026-12-02 (build-capabilities-17d); rewritten in review revision 1 for the single Tools list. Tests the tab with the client interfaces faked:
 * it draws one list from the server's capability list (an invented connection type with invented actions renders, so nothing is hard-coded), marks
 * actions that change data, shows the second-person notice, marks a turned-off action, greys out a type that is not available with its reason, lists
 * refusals under their row, shows single tools as "name vN · single tool", offers Replace only on older style tools, hands a replace to the page in
 * ONE call that saves and publishes nothing, and the ONE Add button asks "What should this agent use?" with a connection path and a REST API tool path.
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
  return <CapabilitiesTab capabilities={caps} onChange={setCaps} readOnly={false} agentProjectId="p1" tools={[]} addableTools={[]} onAddTool={vi.fn()} onRemoveTool={vi.fn()} onReplaceTool={vi.fn()} serverErrors={[]} {...rest} />;
}

const rowOf = (key: string) => screen.getByTestId(`capability-row-${key}`);
const rowText = (key: string) => (rowOf(key).textContent ?? '').replace(/\s+/g, ' ').trim();

describe('CapabilitiesTab: one list from the server list', () => {
  it('draws one list: connection rows read "Type on Connection · actions", and a type that needs none has no "on"', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'read_text', 'click'] }), declared({ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe', 'read_table'] }), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] })]} />, { clients: capabilityClients() });
    const list = await screen.findByTestId('tools-list');
    expect(within(list).queryAllByRole('table')).toHaveLength(0);
    await waitFor(() => expect(rowText('webby')).toContain('on Vendor Portal'));
    expect(rowText('webby')).toContain('Browser on Vendor Portal · Open and navigate, Read page text, Click (changes data)');
    expect(rowText('datastore')).toContain('SQL on DemoLab ERP · Describe, Read table');
    expect(rowText('maths')).toContain('Calculate · Expressions');
    expect(rowText('maths')).not.toContain(' on ');
    expect(within(rowOf('maths')).queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
  });

  it('draws a connection type and actions only the server knows about (nothing is hard-coded)', async () => {
    const types = [...capabilityTypes(), inventedCapability()];
    renderHub(<Harness initial={[declared({ capabilityKey: 'zeta', connectionId: 'z1', allowedOperations: ['frobnicate', 'defrobnicate'] })]} />, { clients: capabilityClients({ capabilityTypesClient: fakeCapabilityClient(types) }) });
    await screen.findByTestId('tools-list');
    expect(rowOf('zeta')).toHaveTextContent('Zeta machine');
    expect(rowOf('zeta')).toHaveTextContent('Frobnicate');
    expect(within(rowOf('zeta')).getByTestId('write-actions')).toHaveTextContent('Defrobnicate (changes data)');
  });

  it('marks only actions that change data, in the write style', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'click', 'type_into'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(within(rowOf('webby')).getByTestId('write-actions')).toHaveTextContent('Click (changes data), Type (changes data)');
    expect(within(rowOf('webby')).getByTestId('write-actions')).not.toHaveTextContent('Open and navigate');
  });

  it('says a second person must publish when an action changes data, and not otherwise', async () => {
    const { unmount } = renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'click', 'type_into'] })]} />, { clients: capabilityClients() });
    expect(await screen.findByTestId('second-person-notice')).toHaveTextContent('Click and Type change data. A second person must publish this version.');
    unmount();
    renderHub(<Harness initial={[declared()]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(screen.queryByTestId('second-person-notice')).not.toBeInTheDocument();
  });

  it('counts a stored login as a reason, and names it in the row', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate'], secureTextAssetName: 'Portal login' })]} />, { clients: capabilityClients() });
    expect(await screen.findByTestId('second-person-notice')).toHaveTextContent('Sign in changes data. A second person must publish this version.');
    expect(rowOf('webby')).toHaveTextContent('Sign in with "Portal login"');
  });

  it('marks a turned-off action a version already holds', async () => {
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'upload_file'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(rowOf('webby')).toHaveTextContent('(turned off)');
    expect(rowOf('webby')).toHaveTextContent('Upload a file (turned off)');
  });

  it('greys out a type that is not available, with the reason, and an unknown one too', async () => {
    renderHub(<Harness initial={[declared({ capabilityKey: 'green_screen', connectionId: 'x', allowedOperations: ['send_keys'] }), declared({ capabilityKey: 'vanished', connectionId: null, allowedOperations: ['q'] })]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(rowOf('green_screen')).toHaveAttribute('data-unavailable', 'true');
    expect(within(rowOf('green_screen')).getByTestId('unavailable-reason')).toHaveTextContent('Not available on this platform yet');
    expect(within(rowOf('green_screen')).queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
    expect(rowOf('vanished')).toHaveTextContent('Unknown connection type');
    expect(within(rowOf('vanished')).getByTestId('unavailable-reason')).toHaveTextContent('does not offer');
  });

  it('says so when the connection is no longer there', async () => {
    renderHub(<Harness initial={[declared({ connectionId: 'ffffffff-0000-0000-0000-000000000000' })]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    await waitFor(() => expect(rowOf('webby')).toHaveTextContent('a connection that is no longer available'));
  });

  it('shows a no-permission note, not connection rows, when the list cannot be read, and still lists single tools', async () => {
    const capabilityTypesClient = { listTypes: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) };
    const tool: PinnedTool = { versionId: 'tv1', label: 'demolaberp_read_invoices v1' };
    renderHub(<Harness initial={[declared()]} tools={[tool]} />, { clients: capabilityClients({ capabilityTypesClient }) });
    expect(await screen.findByText(/You do not have permission to view the list of connection types/)).toBeInTheDocument();
    expect(screen.queryByTestId('capability-row-webby')).not.toBeInTheDocument();
    expect(screen.getByTestId('tool-row-tv1')).toBeInTheDocument();
  });

  it('keeps the word capability out of the visible text of the list', async () => {
    const tool: PinnedTool = { versionId: 'tv1', label: 'demolaberp_read_invoices v1' };
    renderHub(<Harness initial={[declared({ allowedOperations: ['navigate', 'click'] })]} tools={[tool]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(screen.getByRole('heading', { name: 'Tools' })).toBeInTheDocument();
    expect((document.body.textContent ?? '').toLowerCase()).not.toContain('capabilit');
  });
});

describe('CapabilitiesTab: single tool rows', () => {
  it('reads "name vN · single tool" with Remove, and warnings on the row', async () => {
    const onRemoveTool = vi.fn();
    const tool: PinnedTool = { versionId: 'tv1', label: 'demolaberp_read_invoices v1', notices: ['not Published'] };
    renderHub(<Harness initial={[]} tools={[tool]} onRemoveTool={onRemoveTool} />, { clients: capabilityClients() });
    const row = await screen.findByTestId('tool-row-tv1');
    expect((row.textContent ?? '')).toContain('demolaberp_read_invoices v1 · single tool');
    expect(row).toHaveTextContent('not Published');
    fireEvent.click(within(row).getByRole('button', { name: 'Remove demolaberp_read_invoices v1' }));
    expect(onRemoveTool).toHaveBeenCalledWith('tv1');
  });
});

describe('CapabilitiesTab: the one Add button', () => {
  it('asks "What should this agent use?" with a connection choice and a REST API tool choice', async () => {
    renderHub(<Harness initial={[]} />, { clients: capabilityClients() });
    expect(await screen.findByText(/Nothing yet/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const chooser = await screen.findByRole('dialog', { name: 'What should this agent use?' });
    expect(within(chooser).getByRole('button', { name: /A connection/ })).toBeEnabled();
    expect(within(chooser).getByRole('button', { name: /A REST API tool/ })).toBeEnabled();
  });

  it('words the connection hint from the server type list (an invented type is named; Browser is not)', async () => {
    renderHub(<Harness initial={[]} />, { clients: capabilityClients({ capabilityTypesClient: fakeCapabilityClient([inventedCapability()]) }) });
    await screen.findByText(/Nothing yet/);
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const chooser = await screen.findByRole('dialog', { name: 'What should this agent use?' });
    expect(chooser).toHaveTextContent('Zeta machine. You choose the connection');
    expect(chooser).not.toHaveTextContent('Browser');
  });

  it('the connection path adds a connection through the dialog, edits it and removes it', async () => {
    renderHub(<Harness initial={[]} />, { clients: capabilityClients() });
    await screen.findByText(/Nothing yet/);
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    fireEvent.click(await screen.findByRole('button', { name: /A connection/ }));
    fireEvent.change(await screen.findByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    fireEvent.click(within(screen.getByRole('dialog', { name: 'Add a connection' })).getByRole('button', { name: 'Add' }));
    expect(await screen.findByTestId('tools-list')).toBeInTheDocument();
    expect(rowOf('webby')).toHaveTextContent('on Vendor Portal');

    fireEvent.click(screen.getByRole('button', { name: 'Edit Browser' }));
    expect(screen.getByRole('dialog', { name: 'Edit connection' })).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText(/^Click/));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(rowOf('webby')).toHaveTextContent('Click (changes data)');

    fireEvent.click(screen.getByRole('button', { name: 'Remove Browser' }));
    expect(screen.queryByTestId('tools-list')).not.toBeInTheDocument();
  });

  it('the REST API tool path offers only the tool versions the page passes in and pins the chosen one', async () => {
    const onAddTool = vi.fn();
    renderHub(<Harness initial={[]} addableTools={[{ versionId: 'tv9', label: 'send_mail v4' }]} onAddTool={onAddTool} />, { clients: capabilityClients() });
    await screen.findByText(/Nothing yet/);
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    fireEvent.click(await screen.findByRole('button', { name: /A REST API tool/ }));
    const select = await screen.findByLabelText('Add a tool');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Choose a Published tool version', 'send_mail v4']);
    fireEvent.change(select, { target: { value: 'tv9' } });
    expect(onAddTool).toHaveBeenCalledWith('tv9');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('disables the connection choice once every available type is on the agent, but still offers tools', async () => {
    const all = [declared(), declared({ capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe'] }), declared({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'] })];
    renderHub(<Harness initial={all} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const chooser = await screen.findByRole('dialog', { name: 'What should this agent use?' });
    expect(within(chooser).getByRole('button', { name: /A connection/ })).toBeDisabled();
    expect(within(chooser).getByRole('button', { name: /A REST API tool/ })).toBeEnabled();
  });

  it('is read-only on a version that cannot be edited: no Add, Edit, Remove or Replace', async () => {
    const tool: PinnedTool = { versionId: 'tv1', label: 'Read PO v1', definition: toolVersion({ connectionId: CONN_SQL }) };
    renderHub(<Harness initial={[declared()]} readOnly tools={[tool]} />, { clients: capabilityClients() });
    await screen.findByTestId('tools-list');
    expect(screen.queryByRole('button', { name: 'Add' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Edit|^Remove|^Replace/ })).not.toBeInTheDocument();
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

describe('CapabilitiesTab: Replace on an older style tool', () => {
  const sqlTool: PinnedTool = { versionId: 'tv-sql', label: 'Read PO header v2', definition: toolVersion({ toolVersionId: 'tv-sql', connectionId: CONN_SQL, definitionOperationKey: 'read_table', isDefinitionBacked: true }) };
  const httpTool: PinnedTool = { versionId: 'tv-http', label: 'Post to mock ERP v1', definition: toolVersion({ toolVersionId: 'tv-http' }) };

  it('offers Replace only on a tool whose connection a connection type covers', async () => {
    renderHub(<Harness initial={[]} tools={[sqlTool, httpTool]} />, { clients: capabilityClients() });
    const list = await screen.findByTestId('tools-list');
    expect(await within(list).findByRole('button', { name: 'Replace Read PO header v2 with a connection' })).toBeInTheDocument();
    expect(within(list).queryByRole('button', { name: /Replace Post to mock ERP/ })).not.toBeInTheDocument();
    expect(within(list).getByRole('button', { name: 'Remove Post to mock ERP v1' })).toBeInTheDocument();
  });

  it('pre-fills the dialog from the tool, and hands the connection and the tool to the page in one call when added', async () => {
    const onReplaceTool = vi.fn();
    const onChange = vi.fn();
    const onAddTool = vi.fn();
    renderHub(<Harness initial={[]} tools={[sqlTool]} onReplaceTool={onReplaceTool} onChange={onChange} onAddTool={onAddTool} />, { clients: capabilityClients() });
    fireEvent.click(await screen.findByRole('button', { name: 'Replace Read PO header v2 with a connection' }));
    const dialog = await screen.findByRole('dialog', { name: 'Replace with a connection' });
    expect(within(dialog).getByTestId('replace-note')).toHaveTextContent('Nothing is saved or published until you save the draft');
    expect(within(dialog).getByLabelText('Type')).toHaveValue('datastore');
    expect(within(dialog).getByLabelText(/^Connection/)).toHaveValue(CONN_SQL);
    expect(within(dialog).getByLabelText('Describe')).toBeChecked();
    expect(within(dialog).getByLabelText('Read table')).toBeChecked();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Replace' }));
    expect(onReplaceTool).toHaveBeenCalledWith('tv-sql', { capabilityKey: 'datastore', connectionId: CONN_SQL, allowedOperations: ['describe', 'read_table'], secureTextAssetName: null });
    // The tab itself never edits the list for a replace: the page does it together with removing the tool.
    expect(onChange).not.toHaveBeenCalled();
    expect(onAddTool).not.toHaveBeenCalled();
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
  it('needs a connection whose engine an available connection type covers', () => {
    const types = capabilityTypes();
    const conn = { connectionId: CONN_SQL, name: 'x', engine: 'Relational', isUsable: true, credentialTargetType: null, credentialScopeName: null };
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion({ connectionId: CONN_SQL }) }, types, [conn])?.type.key).toBe('datastore');
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion() }, types, [conn])).toBeNull();
    expect(olderStyleOf({ versionId: 'a', label: 'a', definition: toolVersion({ connectionId: CONN_SQL }) }, types, [{ ...conn, engine: 'Terminal' }])).toBeNull();
    expect(olderStyleOf({ versionId: 'a', label: 'a' }, types, [conn])).toBeNull();
  });
});
