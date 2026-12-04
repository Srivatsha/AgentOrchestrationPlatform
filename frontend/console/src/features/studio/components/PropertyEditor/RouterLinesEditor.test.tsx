// File: RouterLinesEditor.test.tsx
// Proves the Router panel and palette item: the "Router" item sits next to Decision in the Logic group and adds an agent.router step; the panel shows the agent pin, what the
// agent reads, one row per outgoing connection (with where it goes) for a name and description, the fallback chooser and its "required" message, an On error connection gets no row,
// typing writes the Lines JSON (and renaming the fallback keeps it the fallback), and a line left on a removed connection can be removed.
// Steps: render the real NodePropertyEditor (and the palette) with the real registry and a small graph; drive it as a user would.

import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import type { IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { NodePalette } from '../Palette/NodePalette';
import { NodePropertyEditor } from './NodePropertyEditor';

const registry = buildNodeTypeRegistry([]);
const definition = registry.get('agent.router')!;

const base: GraphNode = { nodeId: 'r', nodeType: 'agent.router', displayName: 'Route it', properties: {} };
const graphWith = (node: GraphNode, ...edges: [string, string, 'Always' | 'OnFailure'][]): WorkflowGraph => ({
  startNodeId: 'r',
  nodes: [node, ...edges.map(([, to]) => ({ nodeId: to, nodeType: 'terminal', displayName: `Step ${to}`, properties: {} }))],
  edges: edges.map(([id, to, conditionType]) => ({ edgeId: id, fromNodeId: 'r', toNodeId: to, conditionType })),
});

/** Hosts the editor with real state so typing round-trips through the node's properties. */
function Host({ initial, edges, onChange }: { initial: GraphNode; edges: [string, string, 'Always' | 'OnFailure'][]; onChange?: (n: GraphNode) => void }) {
  const [node, setNode] = useState(initial);
  const change = (key: string, value: string) =>
    setNode((n) => {
      const next = { ...n, properties: { ...n.properties, [key]: value } };
      onChange?.(next);
      return next;
    });
  const agentCatalog: IAgentCatalogClient = { listAgents: vi.fn().mockResolvedValue([]), getAgent: vi.fn().mockResolvedValue(null), getToolCallSettings: vi.fn().mockRejectedValue(new Error('no')), getVersionDelegates: vi.fn().mockResolvedValue([]) };
  return <NodePropertyEditor node={node} definition={definition} isStart={false} onPropertyChange={change} onDisplayNameChange={() => {}} onSetAsStart={() => {}} onDelete={() => {}} graph={graphWith(node, ...edges)} registry={registry} agentCatalog={agentCatalog} />;
}

describe('Router palette item', () => {
  it('is listed as "Router" in the Logic group right after Decision, and adds an agent.router step', async () => {
    const onAdd = vi.fn();
    render(<NodePalette nodeTypes={registry} onAddNode={onAdd} catalogStatus="ready" />);
    const logic = screen.getByTestId('palette-group-Logic');
    const items = within(logic).getAllByRole('button').map((b) => b.getAttribute('data-testid'));
    expect(items.indexOf('palette-add-agent.router')).toBe(items.indexOf('palette-add-decision') + 1);
    expect(within(logic).getByTestId('palette-add-agent.router')).toHaveTextContent('Router');
    await userEvent.click(screen.getByTestId('palette-add-agent.router'));
    expect(onAdd).toHaveBeenCalledWith('agent.router');
  });
});

describe('Router panel', () => {
  it('shows the agent pin, what the agent reads, one row per connection, the fallback chooser and the wait limit', () => {
    render(<Host initial={base} edges={[['e1', 'a', 'Always'], ['e2', 'b', 'Always'], ['e3', 'c', 'OnFailure']]} />);
    expect(screen.getByTestId('node-property-editor')).toHaveTextContent('Router');
    expect(screen.getByLabelText(/What the agent reads/)).toBeInTheDocument();
    expect(screen.getByLabelText(/Wait limit in seconds/)).toBeInTheDocument();
    expect(screen.getByTestId('router-line-e1')).toHaveTextContent('goes to Step a');
    expect(screen.getByTestId('router-line-e2')).toHaveTextContent('goes to Step b');
    expect(screen.queryByTestId('router-line-e3')).toBeNull();
    expect(screen.getByTestId('router-fallback')).toBeInTheDocument();
  });

  it('tells the author to draw connections when there are none', () => {
    render(<Host initial={base} edges={[]} />);
    expect(screen.getByTestId('router-no-connections')).toBeInTheDocument();
  });

  it('typing a name and a description writes the Lines JSON for that connection', () => {
    let latest = base;
    render(<Host initial={base} edges={[['e1', 'a', 'Always'], ['e2', 'b', 'Always']]} onChange={(n) => (latest = n)} />);
    fireEvent.change(screen.getByLabelText('Name', { selector: '#router-r-e1-name' }), { target: { value: 'invoice' } });
    fireEvent.change(screen.getByLabelText(/Description/, { selector: '#router-r-e1-description' }), { target: { value: 'It is an invoice' } });
    expect(JSON.parse(latest.properties.Lines!)).toEqual([{ edgeId: 'e1', name: 'invoice', description: 'It is an invoice' }]);
  });

  it('requires a fallback: a message shows until one of the named lines is chosen', () => {
    const lines = JSON.stringify([{ edgeId: 'e1', name: 'invoice', description: 'x' }, { edgeId: 'e2', name: 'other', description: 'y' }]);
    let latest: GraphNode = { ...base, properties: { Lines: lines } };
    render(<Host initial={latest} edges={[['e1', 'a', 'Always'], ['e2', 'b', 'Always']]} onChange={(n) => (latest = n)} />);
    expect(screen.getByTestId('router-fallback-required')).toHaveTextContent('Pick the fallback line');
    const select = within(screen.getByTestId('router-fallback')).getByRole('combobox');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['— choose a line —', 'invoice', 'other']);
    fireEvent.change(select, { target: { value: 'other' } });
    expect(latest.properties.FallbackLine).toBe('other');
    expect(screen.queryByTestId('router-fallback-required')).toBeNull();
    expect(screen.getByTestId('router-line-e2')).toHaveTextContent('fallback');
  });

  it('renaming the fallback line keeps it the fallback', () => {
    const lines = JSON.stringify([{ edgeId: 'e1', name: 'invoice', description: 'x' }, { edgeId: 'e2', name: 'other', description: 'y' }]);
    let latest: GraphNode = { ...base, properties: { Lines: lines, FallbackLine: 'other' } };
    render(<Host initial={latest} edges={[['e1', 'a', 'Always'], ['e2', 'b', 'Always']]} onChange={(n) => (latest = n)} />);
    fireEvent.change(screen.getByLabelText('Name', { selector: '#router-r-e2-name' }), { target: { value: 'misc' } });
    expect(latest.properties.FallbackLine).toBe('misc');
  });

  it('shows the server problems in plain words and lets a line on a removed connection be removed', () => {
    const lines = JSON.stringify([{ edgeId: 'e1', name: 'invoice', description: 'x' }, { edgeId: 'gone', name: 'old', description: 'z' }]);
    let latest: GraphNode = { ...base, properties: { Lines: lines, FallbackLine: 'invoice' } };
    render(<Host initial={latest} edges={[['e1', 'a', 'Always'], ['e2', 'b', 'Always']]} onChange={(n) => (latest = n)} />);
    const problems = screen.getByTestId('router-line-problems');
    expect(problems).toHaveTextContent('the agent could never choose it');
    expect(problems).toHaveTextContent('not drawn on a connection that leaves this step');
    fireEvent.click(within(screen.getByTestId('router-stale-gone')).getByRole('button', { name: 'Remove line' }));
    expect(JSON.parse(latest.properties.Lines!)).toEqual([{ edgeId: 'e1', name: 'invoice', description: 'x' }]);
  });
});
