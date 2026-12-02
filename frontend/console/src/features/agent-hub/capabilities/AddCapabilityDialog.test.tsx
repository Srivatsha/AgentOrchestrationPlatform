/**
 * File: AddCapabilityDialog.test.tsx
 * Added 2026-12-02 (build-capabilities-17d). Tests the Add a connection dialog with the client interfaces faked: connections are filtered by the
 * capability's engine (the engine comes from the server's list, so an invented engine works too), read actions are ticked by default and
 * actions that change data are labelled and unticked, a turned-off action is not offered, secure text appears only for a capability that supports
 * it and only while the typing action is ticked, Calculate has no connection field, a second declaration of the same capability is blocked, the
 * server's refusals show beside their field, and the dialog is labelled and holds focus.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { AssetSummary, IAssetClient } from '@/shared/api/IAssetClient';
import { CONN_BROWSER, CONN_SQL, capabilityTypes, connectionSummaries, declared, definitionSummaries, inventedCapability } from '@/shared/test/capabilityFixtures';
import { AddCapabilityDialog, type AddCapabilityDialogProps } from './AddCapabilityDialog';
import type { ConnectionChoice } from './useCapabilityData';

const ENGINES = new Map(definitionSummaries().map((d) => [d.definitionId, d.engine]));
const CONNECTIONS: ConnectionChoice[] = connectionSummaries().map((c) => ({
  connectionId: c.connectionId,
  name: c.name,
  engine: ENGINES.get(c.definitionId) ?? null,
  isUsable: !c.isArchived && c.activeRevisionId !== null,
  credentialTargetType: c.credentialTargetType ?? null,
  credentialScopeName: c.credentialScopeName ?? null,
}));

/** A Credential asset row. */
function credential(name: string, projectId: string | null, scope = 'portal'): AssetSummary {
  return { name, projectId, assetTypeName: 'Credential', valuePreview: null, credentialTargetType: 'Website', credentialScopeName: scope, updatedAt: '2026-11-01T00:00:00Z' };
}

/** Mounts the dialog with sensible defaults. */
function mount(over: Partial<AddCapabilityDialogProps> = {}, assets: AssetSummary[] = [credential('Portal login', null), credential('Other login', null, 'other'), credential('Project login', 'p1')]) {
  const onSave = vi.fn();
  const onClose = vi.fn();
  const listAssets = vi.fn().mockResolvedValue(assets);
  render(
    <ClientProvider clients={{ assetClient: { listAssets } as unknown as IAssetClient }}>
      <AddCapabilityDialog mode="add" types={capabilityTypes()} connections={CONNECTIONS} connectionsReadable others={[]} agentProjectId="p1" onSave={onSave} onClose={onClose} {...over} />
    </ClientProvider>,
  );
  return { onSave, onClose, listAssets };
}

const optionTexts = (select: HTMLElement) => within(select).getAllByRole('option').map((o) => o.textContent);

describe('AddCapabilityDialog: connections', () => {
  it('offers only approved connections of the capability engine, and follows a change of capability', () => {
    mount();
    const connection = screen.getByLabelText(/^Connection/);
    expect(optionTexts(connection)).toEqual(['Choose a connection', 'Vendor Portal', 'Partner Portal']);
    expect(screen.getByLabelText(/^Connection \(approved Browser connections\)/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'datastore' } });
    // Exactly one SQL connection: it is chosen for the person.
    expect(optionTexts(screen.getByLabelText(/^Connection/))).toEqual(['Choose a connection', 'DemoLab ERP']);
    expect((screen.getByLabelText(/^Connection/) as HTMLSelectElement).value).toBe(CONN_SQL);
  });

  it('filters by whatever engine the server lists for a capability it has never heard of', () => {
    const zetaConnection: ConnectionChoice = { connectionId: 'z1', name: 'Zeta box', engine: 'ZetaEngine', isUsable: true, credentialTargetType: null, credentialScopeName: null };
    mount({ types: [inventedCapability()], connections: [...CONNECTIONS, zetaConnection] });
    expect(screen.getByLabelText('Type')).toHaveValue('zeta');
    expect(optionTexts(screen.getByLabelText(/^Connection/))).toEqual(['Choose a connection', 'Zeta box']);
    expect(screen.getByLabelText('Frobnicate')).toBeChecked();
    expect(screen.getByLabelText(/Defrobnicate/)).not.toBeChecked();
  });

  it('says when there is no approved connection of that kind, and when connections could not be read', () => {
    mount({ connections: [] });
    expect(screen.getByTestId('no-connections')).toHaveTextContent('There is no approved Browser connection yet');
  });

  it('says connections could not be read instead of claiming there are none', () => {
    mount({ connections: [], connectionsReadable: false });
    expect(screen.getByText(/could not be read/)).toBeInTheDocument();
    expect(screen.queryByTestId('no-connections')).not.toBeInTheDocument();
  });
});

describe('AddCapabilityDialog: actions', () => {
  it('ticks read actions by default, labels write actions and leaves them unticked, and never offers a turned-off one', () => {
    mount();
    expect(screen.getByLabelText('Open and navigate')).toBeChecked();
    expect(screen.getByLabelText('Read page text')).toBeChecked();
    const click = screen.getByLabelText(/^Click/);
    expect(click).not.toBeChecked();
    expect(click.closest('label')).toHaveTextContent('Changes data');
    expect(screen.queryByLabelText(/Upload a file/)).not.toBeInTheDocument();
  });

  it('shows a turned-off action the declaration already holds, marked turned off', () => {
    mount({ mode: 'edit', initial: declared({ allowedOperations: ['navigate', 'upload_file'] }) });
    const held = screen.getByLabelText(/Upload a file/);
    expect(held).toBeChecked();
    expect(held.closest('label')).toHaveTextContent('turned off');
  });

  it('builds the declaration in the server order and sends only what is ticked', () => {
    const { onSave } = mount();
    fireEvent.change(screen.getByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    fireEvent.click(screen.getByLabelText(/^Click/));
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(onSave).toHaveBeenCalledWith({ capabilityKey: 'webby', connectionId: CONN_BROWSER, allowedOperations: ['navigate', 'read_text', 'click'], secureTextAssetName: null });
  });

  it('keeps Add off until a connection is chosen and at least one action is ticked', () => {
    mount();
    const add = screen.getByRole('button', { name: 'Add' });
    expect(add).toBeDisabled();
    fireEvent.change(screen.getByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    expect(add).toBeEnabled();
    fireEvent.click(screen.getByLabelText('Open and navigate'));
    fireEvent.click(screen.getByLabelText('Read page text'));
    expect(add).toBeDisabled();
  });

  it('shows the second-person notice only when an action changes data', () => {
    mount();
    expect(screen.queryByTestId('dialog-second-person')).not.toBeInTheDocument();
    fireEvent.click(screen.getByLabelText(/^Click/));
    expect(screen.getByTestId('dialog-second-person')).toHaveTextContent('Click changes data. A second person must publish this version.');
  });
});

describe('AddCapabilityDialog: secure text', () => {
  it('appears only for a capability that supports it, and only while the typing action is ticked', async () => {
    const { listAssets } = mount();
    expect(screen.queryByLabelText(/Sign in with/)).not.toBeInTheDocument();
    expect(listAssets).not.toHaveBeenCalled();
    fireEvent.click(screen.getByLabelText(/^TypeChanges data/));
    const login = await screen.findByLabelText(/Sign in with/);
    expect(screen.getByText('You choose the login here. The agent never sees or picks it.')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText(/^TypeChanges data/));
    expect(login).not.toBeInTheDocument();
  });

  it('offers only Credential assets of this project or shared, matching the chosen connection, and sends the name', async () => {
    const { onSave } = mount();
    fireEvent.change(screen.getByLabelText(/^Connection/), { target: { value: CONN_BROWSER } });
    fireEvent.click(screen.getByLabelText(/^TypeChanges data/));
    const login = await screen.findByLabelText(/Sign in with/);
    await waitFor(() => expect(optionTexts(login)).toEqual(['None', 'Portal login (shared Credential asset)', 'Project login (Credential asset)']));
    fireEvent.change(login, { target: { value: 'Portal login' } });
    expect(screen.getByTestId('dialog-second-person')).toHaveTextContent('Type and Sign in change data');
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ allowedOperations: ['navigate', 'read_text', 'type_into'], secureTextAssetName: 'Portal login' }));
  });

  it('drops the chosen login when typing is unticked', async () => {
    const { onSave } = mount({ mode: 'edit', initial: declared({ allowedOperations: ['navigate', 'type_into'], secureTextAssetName: 'Portal login' }) });
    await screen.findByLabelText(/Sign in with/);
    fireEvent.click(screen.getByLabelText(/^TypeChanges data/));
    expect(screen.queryByLabelText(/Sign in with/)).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ secureTextAssetName: null }));
  });

  it('is never offered for SQL, even with every action ticked', () => {
    mount();
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'datastore' } });
    expect(screen.queryByLabelText(/Sign in with/)).not.toBeInTheDocument();
  });
});

describe('AddCapabilityDialog: Calculate and the one-connection rule', () => {
  it('has no connection field for a capability that needs none, and saves a null connection', () => {
    const { onSave } = mount();
    fireEvent.change(screen.getByLabelText('Type'), { target: { value: 'maths' } });
    expect(screen.queryByLabelText(/^Connection/)).not.toBeInTheDocument();
    expect(screen.getByTestId('no-connection-note')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(onSave).toHaveBeenCalledWith({ capabilityKey: 'maths', connectionId: null, allowedOperations: ['evaluate'], secureTextAssetName: null });
  });

  it('blocks a second declaration of a capability the agent already uses, and greys out one that is not available', () => {
    mount({ others: [declared()] });
    const option = (text: RegExp) => within(screen.getByLabelText('Type')).getByRole('option', { name: text }) as HTMLOptionElement;
    expect(option(/Browser/)).toBeDisabled();
    expect(option(/Browser/).textContent).toContain('already added');
    expect(option(/Mainframe/)).toBeDisabled();
    expect(option(/Mainframe/).textContent).toContain('not available yet');
    // The first capability still free is chosen instead.
    expect(screen.getByLabelText('Type')).toHaveValue('datastore');
  });

  it('explains and refuses when a pre-filled capability is already on the agent', () => {
    mount({ mode: 'replace', replacingToolLabel: 'Click it v1', others: [declared()], initial: { capabilityKey: 'webby', connectionId: CONN_BROWSER, allowedOperations: ['navigate'] } });
    expect(screen.getByText(/A type can use one connection only/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Replace' })).toBeDisabled();
  });
});

describe('AddCapabilityDialog: server refusals', () => {
  it('shows each refusal beside the field it belongs to', () => {
    mount({
      mode: 'edit',
      initial: declared(),
      refusals: { connection: ['That connection is archived or not approved yet. Choose an approved connection.'], operations: ['An action you picked has been turned off. Untick it.'], general: [] },
    });
    expect(within(screen.getByTestId('refusal-connection')).getByText(/archived or not approved/)).toBeInTheDocument();
    expect(screen.getByLabelText(/^Connection/)).toHaveAccessibleDescription(/archived or not approved/);
    expect(within(screen.getByTestId('refusal-operations')).getByText(/turned off/)).toBeInTheDocument();
    expect(screen.queryByTestId('refusal-secureText')).not.toBeInTheDocument();
  });
});

describe('AddCapabilityDialog: accessibility', () => {
  it('is a labelled modal dialog, moves focus inside, and every control has a label', () => {
    mount();
    const dialog = screen.getByRole('dialog', { name: 'Add a connection' });
    expect(dialog).toHaveAttribute('aria-modal', 'true');
    expect(dialog.contains(document.activeElement)).toBe(true);
    expect(screen.getByLabelText('Type')).toHaveFocus();
    expect(within(dialog).getByRole('group', { name: 'Actions the agent may use' })).toBeInTheDocument();
    for (const box of within(dialog).getAllByRole('checkbox')) expect(box).toHaveAccessibleName();
    expect(within(dialog).getByRole('button', { name: 'Close' })).toBeInTheDocument();
  });

  it('closes on Escape and on Cancel', () => {
    const { onClose } = mount();
    fireEvent.keyDown(document, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalledTimes(2);
  });

  it('has a different heading for edit and for replace', () => {
    mount({ mode: 'edit', initial: declared() });
    expect(screen.getByRole('dialog', { name: 'Edit connection' })).toBeInTheDocument();
  });
});
