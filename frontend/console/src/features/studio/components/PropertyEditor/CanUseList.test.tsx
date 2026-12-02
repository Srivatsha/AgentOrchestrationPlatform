// File: CanUseList.test.tsx
// Added 2026-12-02 (build-capabilities-17d). Tests the agent step's Can use list: it shows "Browser on Vendor Portal", "SQL on DemoLab ERP" and
// "Calculate" from the model; a connection without an approved link gets the warning "This project has no approved link to Vendor Portal." and a
// "Link it in Projects" link to the project's Connections tab; the list shows nothing for a step that is not an agent step or whose version is not
// known; and the Validation panel's warning for the same model says exactly the same thing.

import { render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { capabilityLinkWarnings, type CapabilityUseItem, type CapabilityUseModel } from '../../domain/validation/capabilityLinks';
import { ValidationPanel } from '../ValidationPanel/ValidationPanel';
import { CanUseList } from './CanUseList';

const V1 = '22222222-2222-2222-2222-222222222221';
const node: GraphNode = { nodeId: 'check', nodeType: 'agent.invoke', properties: { AgentId: 'x', AgentVersionId: V1 } };

const items: CapabilityUseItem[] = [
  { capabilityKey: 'webby', capabilityName: 'Browser', connectionId: 'c1', connectionName: 'Vendor Portal', link: 'missing' },
  { capabilityKey: 'datastore', capabilityName: 'SQL', connectionId: 'c2', connectionName: 'DemoLab ERP', link: 'approved' },
  { capabilityKey: 'maths', capabilityName: 'Calculate', connectionId: null, connectionName: null, link: 'none' },
];
const model: CapabilityUseModel = { byVersion: new Map([[V1, items]]) };

/** Renders the list under a router (the warning holds a link). */
function mount(over: { node?: GraphNode; model?: CapabilityUseModel; projectId?: string | null } = {}) {
  return render(
    <MemoryRouter>
      <CanUseList node={over.node ?? node} model={over.model ?? model} projectId={over.projectId === undefined ? 'p1' : over.projectId} />
    </MemoryRouter>,
  );
}

describe('CanUseList', () => {
  it('lists what the agent can use, with the connection in bold', () => {
    mount();
    const list = screen.getByRole('list', { name: 'What this agent can use' });
    const rows = within(list).getAllByRole('listitem');
    expect(rows.map((r) => r.textContent)).toEqual(['Browser on Vendor Portal (no approved link)', 'SQL on DemoLab ERP', 'Calculate']);
    expect(within(rows[0]).getByText('Vendor Portal').tagName).toBe('STRONG');
    expect(rows[0]).toHaveAttribute('data-link', 'missing');
    expect(rows[1]).toHaveAttribute('data-link', 'approved');
    expect(screen.getByRole('heading', { name: 'Can use' })).toBeInTheDocument();
  });

  it('warns about a connection with no approved link, with a link to the project Connections tab', () => {
    mount();
    const warnings = screen.getAllByTestId('can-use-warning');
    expect(warnings).toHaveLength(1);
    expect(warnings[0]).toHaveTextContent('This project has no approved link to Vendor Portal.');
    expect(within(warnings[0]).getByRole('link', { name: 'Link it in Projects' })).toHaveAttribute('href', '/projects/p1?tab=connections');
  });

  it('gives no warning when every link is approved or unknown', () => {
    mount({ model: { byVersion: new Map([[V1, items.map((i) => ({ ...i, link: i.connectionId ? ('approved' as const) : ('none' as const) }))]]) } });
    expect(screen.queryByTestId('can-use-warning')).not.toBeInTheDocument();
    mount({ model: { byVersion: new Map([[V1, [{ ...items[0], link: 'unknown' as const }]]]) } });
    expect(screen.getAllByTestId('can-use-list').length).toBe(2);
    expect(screen.queryByTestId('can-use-warning')).not.toBeInTheDocument();
  });

  it('says a version with no capabilities uses only its tools', () => {
    mount({ model: { byVersion: new Map([[V1, []]]) } });
    expect(screen.getByText('This agent version uses only its tools.')).toBeInTheDocument();
  });

  it('shows nothing for a step that is not an agent step, has no pin, or whose version is not known', () => {
    mount({ node: { ...node, nodeType: 'tool.run' } });
    mount({ node: { ...node, properties: { AgentId: 'x' } } });
    mount({ model: { byVersion: new Map() } });
    expect(screen.queryByTestId('can-use-list')).not.toBeInTheDocument();
  });

  it('shows the very same warning in the Validation panel for the same model', () => {
    const graph: WorkflowGraph = { startNodeId: 'check', nodes: [node], edges: [] };
    const issues = capabilityLinkWarnings(graph, model);
    render(<ValidationPanel issues={issues} />);
    expect(issues).toHaveLength(1);
    const panelText = within(screen.getByTestId('validation-panel')).getByText(/no approved link to Vendor Portal/).textContent ?? '';
    mount();
    const listText = screen.getByTestId('can-use-warning').textContent ?? '';
    // The panel row adds its code; the sentence itself is identical in both places.
    expect(panelText).toContain(issues[0].message);
    expect(listText).toContain(issues[0].message);
  });
});
