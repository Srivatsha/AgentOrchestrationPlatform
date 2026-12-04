/**
 * File: AgentsTab.kinds.test.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). Tests the kind parts of the Agents tab with the client interfaces faked: the Kind chip uses the server's short label (never the code),
 * the Calls cell ("2 agents" or a dash), the "All kinds / <short label>" filter that is hidden while only one kind is available, and the New agent kind choice (cards with the server's
 * full label, only available kinds, skipped when one is available) whose chosen kind travels to the editor.
 */
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import type { AgentKind, AgentSummary } from '@/shared/api/IAgentCatalogClient';
import { AGENT_KINDS_ALL, AGENT_SUMMARY, fakeAgentClient, renderHub } from '@/shared/test/agentHubFixtures';
import { AgentsTab, callsLabel } from './AgentsTab';

const MANAGE = [PERMISSIONS.agentsView, PERMISSIONS.agentsManage];

/** Two kinds available, one planned (the server decides; this is sample data). */
const TWO_AVAILABLE: AgentKind[] = [
  { code: 'Reasoning', shortLabel: 'AI', label: 'In-house AI agent', description: 'Thinks with a model.', isAvailable: true, sortOrder: 1 },
  { code: 'External', shortLabel: 'Outside', label: 'Outside agent', description: 'Runs elsewhere.', isAvailable: true, sortOrder: 2 },
  { code: 'Deterministic', shortLabel: 'Rules', label: 'Rule-based agent', description: 'Fixed rules.', isAvailable: false, sortOrder: 3 },
];

const OTHER: AgentSummary = { ...AGENT_SUMMARY, agentId: '99999999-9999-9999-9999-999999999999', name: 'Courier', kind: 'External', delegateCount: 0 };
const LEAD: AgentSummary = { ...AGENT_SUMMARY, kind: 'Reasoning', delegateCount: 2 };

/** Mounts the tab with the given kinds and agents. */
function mount(kinds: AgentKind[], agents: AgentSummary[], extra: { creating?: boolean; onOpen?: (id: string, kind?: string) => void; client?: ReturnType<typeof fakeAgentClient> } = {}) {
  const client = extra.client ?? fakeAgentClient({ listAgentKinds: vi.fn().mockResolvedValue(kinds), listAgentSummariesPage: vi.fn().mockResolvedValue({ items: agents, totalCount: agents.length }) });
  renderHub(<AgentsTab projectId={null} onOpen={extra.onOpen ?? vi.fn()} creating={extra.creating} onCreatingChange={vi.fn()} />, { codes: MANAGE, clients: { agentAuthoringClient: client } });
  return client;
}

describe('callsLabel', () => {
  it('says "2 agents", "1 agent" or a dash', () => {
    expect(callsLabel(2)).toBe('2 agents');
    expect(callsLabel(1)).toBe('1 agent');
    expect(callsLabel(0)).toBe('—');
    expect(callsLabel(undefined)).toBe('—');
  });
});

describe('Agents tab: kind and calls', () => {
  it('shows the Kind chip with the short label (never the code) and the Calls cell', async () => {
    mount(TWO_AVAILABLE, [LEAD, OTHER]);
    const table = await screen.findByRole('table', { name: 'Agents' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Name', 'Kind', 'Calls', 'Project', 'Owner', 'Latest version', 'Status', 'Where used']);
    const lead = within(table).getByRole('row', { name: /Triage agent/ });
    expect(within(lead).getByTestId('kind-chip')).toHaveTextContent('AI');
    expect(within(lead).getByText('2 agents')).toBeInTheDocument();
    const other = within(table).getByRole('row', { name: /Courier/ });
    expect(within(other).getByTestId('kind-chip')).toHaveTextContent('Outside');
    expect(within(other).getByText('—')).toBeInTheDocument();
    expect(table.textContent).not.toMatch(/Reasoning|External|Deterministic/);
  });

  it('shows no chip for an agent whose kind the server does not list, and none while the kinds could not be read', async () => {
    mount([], [{ ...LEAD, kind: 'Mystery' }]);
    const table = await screen.findByRole('table', { name: 'Agents' });
    expect(within(table).queryByTestId('kind-chip')).not.toBeInTheDocument();
    expect(table.textContent).not.toContain('Mystery');
  });

  it('hides the kind filter while only one kind is available', async () => {
    mount(AGENT_KINDS_ALL, [LEAD]);
    await screen.findByRole('table', { name: 'Agents' });
    await waitFor(() => expect(screen.getByTestId('kind-chip')).toBeInTheDocument());
    expect(screen.queryByRole('group', { name: 'Filter by kind' })).not.toBeInTheDocument();
  });

  it('filters by kind with "All kinds" and one segment per available kind', async () => {
    mount(TWO_AVAILABLE, [LEAD, OTHER]);
    const filter = await screen.findByRole('group', { name: 'Filter by kind' });
    expect(within(filter).getAllByRole('button').map((b) => b.textContent)).toEqual(['All kinds', 'AI', 'Outside']);
    fireEvent.click(within(filter).getByRole('button', { name: 'Outside' }));
    const table = screen.getByRole('table', { name: 'Agents' });
    expect(within(table).queryByText('Triage agent')).not.toBeInTheDocument();
    expect(within(table).getByText('Courier')).toBeInTheDocument();
    fireEvent.click(within(filter).getByRole('button', { name: 'All kinds' }));
    expect(within(screen.getByRole('table', { name: 'Agents' })).getByText('Triage agent')).toBeInTheDocument();
  });
});

describe('Agents tab: New agent kind choice', () => {
  it('asks the kind on cards (full label, available kinds only), then the name form, and hands the kind to the editor', async () => {
    const onOpen = vi.fn();
    const client = mount(TWO_AVAILABLE, [LEAD], { creating: true, onOpen });
    const cards = await screen.findAllByTestId('kind-card');
    expect(cards.map((c) => c.querySelector('span')?.textContent)).toEqual(['In-house AI agent', 'Outside agent']);
    expect(screen.queryByText('Rule-based agent')).not.toBeInTheDocument();
    fireEvent.click(cards[1]);
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Courier 2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create agent' }));
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith(expect.any(String), 'External'));
    expect(client.createAgent).toHaveBeenCalledWith(expect.objectContaining({ name: 'Courier 2' }));
  });

  it('skips the choice and goes straight to the name form when only one kind is available', async () => {
    const onOpen = vi.fn();
    mount(AGENT_KINDS_ALL, [LEAD], { creating: true, onOpen });
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Solo' } });
    expect(screen.queryByTestId('kind-card')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Create agent' }));
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith(expect.any(String), 'Reasoning'));
  });
});
