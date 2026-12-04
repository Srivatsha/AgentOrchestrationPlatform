/**
 * File: AgentCallsSection.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests "Agents this agent may call" with the client interfaces faked: pinned rows show name, version chip, kind chip and the callee's contract
 * read-only (no input for it); Remove calls the delete route; the add panel is fed by the callable route (search narrows, callable rows have Add, refused rows are greyed with a short chip and
 * the server's reason); Add calls the put route; a server refusal is shown and changes nothing; a published version or a read-only person gets the list only; the depth in the note comes from the setting.
 */
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { AgentDelegate } from '@/shared/api/IAgentCatalogClient';
import { AGENT_ID, AGENT_KINDS_ALL, AGENT_V2, fakeAgentClient } from '@/shared/test/agentHubFixtures';
import { AgentCallsSection } from './AgentCallsSection';
import { contractLine, refusalChip, schemaFieldNames } from './delegateWords';

const INPUT = '{"type":"object","properties":{"invoice":{"type":"string"},"vendor":{"type":"string"}}}';
const OUTPUT = '{"type":"object","properties":{"approved":{"type":"boolean"},"reason":{"type":"string"}}}';

/** A callee as the server returns it. */
function callee(over: Partial<AgentDelegate> = {}): AgentDelegate {
  return { agentVersionId: 'c1', agentId: 'a-c1', agentName: 'Checker', versionNumber: 3, kind: 'Reasoning', description: null, projectId: null, inputSchemaJson: INPUT, outputSchemaJson: OUTPUT, isCallable: true, refusalCode: null, refusalMessage: null, ...over };
}

/** Mounts the section for a draft (or a published version) with a fake client. */
function mount(client: ReturnType<typeof fakeAgentClient>, props: Partial<React.ComponentProps<typeof AgentCallsSection>> = {}) {
  return render(
    <MemoryRouter>
      <ClientProvider clients={{ agentAuthoringClient: client }}>
        <AgentCallsSection agentId={AGENT_ID} versionId={AGENT_V2} isDraft readOnly={false} kinds={AGENT_KINDS_ALL} {...props} />
      </ClientProvider>
    </MemoryRouter>,
  );
}

describe('delegateWords', () => {
  it('words refusals shortly with a generic fallback, and reads field names from a schema', () => {
    expect(refusalChip('DELEGATE_NOT_READ_ONLY')).toBe('Can write');
    expect(refusalChip('DELEGATE_NOT_PUBLISHED')).toBe('Not published');
    expect(refusalChip('SOMETHING_NEW')).toBe("Can't add");
    expect(refusalChip(null)).toBe("Can't add");
    expect(schemaFieldNames(INPUT)).toEqual(['invoice', 'vendor']);
    expect(schemaFieldNames('not json')).toEqual([]);
    expect(schemaFieldNames(null)).toEqual([]);
    expect(contractLine(INPUT, OUTPUT)).toBe('Reads invoice, vendor · returns approved, reason');
    expect(contractLine(null, OUTPUT)).toBe('Returns approved, reason');
  });
});

describe('AgentCallsSection', () => {
  it('lists the pinned agents with version and kind chips and the callee contract read-only, plus the shared-limits note', async () => {
    const client = fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue([callee()]) });
    mount(client);
    const row = await screen.findByTestId('pinned-agent');
    expect(within(row).getByText('Checker')).toBeInTheDocument();
    expect(within(row).getByText('v3')).toBeInTheDocument();
    expect(within(row).getByTestId('kind-chip')).toHaveTextContent('AI');
    expect(row).toHaveTextContent('Reads invoice, vendor · returns approved, reason');
    // The contract is text, never an input the caller could edit.
    expect(within(row).queryByRole('textbox')).not.toBeInTheDocument();
    expect(screen.getByText("Shares this step's limits · at most 3 levels deep")).toBeInTheDocument();
    expect(client.getVersionDelegates).toHaveBeenCalledWith(AGENT_V2);
  });

  it('always says the lead\'s limits are shared, and suggests turns only when pins exist and Max iterations is below 3 per agent plus 2', async () => {
    const two = [callee(), callee({ agentVersionId: 'c2', agentName: 'Other' })];
    const { unmount } = mount(fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue(two) }), { maxIterations: 7 });
    await screen.findAllByTestId('pinned-agent');
    expect(screen.getByTestId('shared-limit-note')).toHaveTextContent('shared by every agent it calls');
    expect(screen.getByTestId('turns-hint')).toHaveTextContent('at least 8');
    unmount();
    const again = mount(fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue(two) }), { maxIterations: 8 });
    await screen.findAllByTestId('pinned-agent');
    expect(screen.queryByTestId('turns-hint')).not.toBeInTheDocument();
    again.unmount();
    mount(fakeAgentClient(), { maxIterations: 1 });
    expect(await screen.findByText('None yet.')).toBeInTheDocument();
    expect(screen.queryByTestId('turns-hint')).not.toBeInTheDocument();
    expect(screen.getByTestId('shared-limit-note')).toBeInTheDocument();
  });

  it('takes the depth in the note from the tenant setting when it is known', async () => {
    mount(fakeAgentClient(), { maxDepth: 2 });
    expect(await screen.findByText("Shares this step's limits · at most 2 levels deep")).toBeInTheDocument();
  });

  it('Remove calls the delete route and drops the row', async () => {
    const client = fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue([callee()]) });
    mount(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Remove Checker' }));
    await waitFor(() => expect(client.removeDelegate).toHaveBeenCalledWith(AGENT_V2, 'c1'));
    await waitFor(() => expect(screen.queryByTestId('pinned-agent')).not.toBeInTheDocument());
  });

  it('the add panel comes from the callable route: callable rows have Add, refused rows are greyed with a chip and the reason, search narrows', async () => {
    const callable = [
      callee({ agentVersionId: 'c2', agentName: 'Lookup', versionNumber: 1 }),
      callee({ agentVersionId: 'c3', agentName: 'Writer', versionNumber: 2, isCallable: false, refusalCode: 'DELEGATE_NOT_READ_ONLY', refusalMessage: 'It changes data, so it cannot be called.' }),
      callee({ agentVersionId: 'c4', agentName: 'Odd', versionNumber: 1, isCallable: false, refusalCode: 'NEW_CODE', refusalMessage: 'Not today.' }),
    ];
    const client = fakeAgentClient({ listCallableAgents: vi.fn().mockResolvedValue(callable) });
    mount(client);
    fireEvent.click(await screen.findByRole('button', { name: '+ Add an agent' }));
    const rows = await screen.findAllByTestId('callable-agent');
    expect(client.listCallableAgents).toHaveBeenCalledWith(AGENT_ID);
    expect(rows.map((r) => r.getAttribute('data-callable'))).toEqual(['true', 'false', 'false']);
    expect(within(rows[0]).getByRole('button', { name: 'Add Lookup v1' })).toBeInTheDocument();
    expect(within(rows[1]).queryByRole('button')).not.toBeInTheDocument();
    expect(within(rows[1]).getByText('Can write')).toBeInTheDocument();
    expect(within(rows[1]).getByText('It changes data, so it cannot be called.')).toBeInTheDocument();
    expect(rows[1].className).toContain('opacity-60');
    expect(within(rows[2]).getByText("Can't add")).toBeInTheDocument();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search agents' }), { target: { value: 'writ' } });
    expect(screen.getAllByTestId('callable-agent')).toHaveLength(1);
    expect(screen.getByText('Writer')).toBeInTheDocument();
  });

  it('Add calls the put route and shows the pinned agent; an agent already pinned is not offered again', async () => {
    const added = callee({ agentVersionId: 'c2', agentName: 'Lookup', versionNumber: 1 });
    const client = fakeAgentClient({ listCallableAgents: vi.fn().mockResolvedValue([added]), addDelegate: vi.fn().mockResolvedValue([added]) });
    mount(client);
    fireEvent.click(await screen.findByRole('button', { name: '+ Add an agent' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Add Lookup v1' }));
    await waitFor(() => expect(client.addDelegate).toHaveBeenCalledWith(AGENT_V2, 'c2'));
    const pinned = await screen.findByTestId('pinned-agent');
    expect(pinned).toHaveTextContent('Lookup');
    expect(screen.queryByTestId('callable-agent')).not.toBeInTheDocument();
  });

  it('shows the server refusal and pins nothing when Add is refused', async () => {
    const one = callee({ agentVersionId: 'c2', agentName: 'Lookup', versionNumber: 1 });
    const client = fakeAgentClient({ listCallableAgents: vi.fn().mockResolvedValue([one]), addDelegate: vi.fn().mockRejectedValue(new ApiError('This would be 4 levels deep.', 400, 'validation', 'DELEGATION_DEPTH')) });
    mount(client);
    fireEvent.click(await screen.findByRole('button', { name: '+ Add an agent' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Add Lookup v1' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('This would be 4 levels deep.');
    expect(screen.queryByTestId('pinned-agent')).not.toBeInTheDocument();
  });

  it('is read-only for a published version, a read-only person, and offers a hint when there is no version yet', async () => {
    const pinned = fakeAgentClient({ getVersionDelegates: vi.fn().mockResolvedValue([callee()]) });
    const { unmount } = mount(pinned, { isDraft: false });
    await screen.findByTestId('pinned-agent');
    expect(screen.queryByRole('button', { name: /Add an agent/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Remove Checker' })).not.toBeInTheDocument();
    unmount();
    const second = mount(pinned, { readOnly: true });
    await screen.findByTestId('pinned-agent');
    expect(screen.queryByRole('button', { name: /Add an agent/ })).not.toBeInTheDocument();
    second.unmount();
    const fresh = fakeAgentClient();
    mount(fresh, { versionId: null, isDraft: false });
    expect(await screen.findByText('Save a draft first, then add agents.')).toBeInTheDocument();
    expect(fresh.getVersionDelegates).not.toHaveBeenCalled();
  });
});
