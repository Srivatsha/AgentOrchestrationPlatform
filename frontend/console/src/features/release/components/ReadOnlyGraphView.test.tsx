/**
 * File: ReadOnlyGraphView.test.tsx
 * Tests the Live config Structure view: type badges through the single node-type mapping, start and end
 * markers, URL links with a safe rel, expression and JSON values in code blocks, edges as "from → to (condition)",
 * and the property display rules.
 */
import { render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { WorkflowGraph } from '@/features/studio/domain/types';
import { describeProperty, nodeTypeBadgeClass } from './nodeTypeStyle';
import { ReadOnlyGraphView } from './ReadOnlyGraphView';

const graph: WorkflowGraph = {
  startNodeId: 'fetch',
  nodes: [
    { nodeId: 'fetch', nodeType: 'toolkit.http', displayName: 'Fetch claim', properties: { Url: 'https://example.test/claims/1', Method: 'GET', MaxRetries: '3' } },
    { nodeId: 'shape', nodeType: 'transform.set', properties: { Fields: 'total = {{nodes.fetch.output.body}}', Mode: 'replace' } },
    { nodeId: 'done', nodeType: 'terminal', properties: {} },
  ],
  edges: [
    { edgeId: 'e1', fromNodeId: 'fetch', toNodeId: 'shape', conditionType: 'OnSuccess' },
    { edgeId: 'e2', fromNodeId: 'shape', toNodeId: 'done', conditionType: 'Always' },
  ],
};

describe('ReadOnlyGraphView', () => {
  it('marks the start and end nodes and badges every node by type', () => {
    render(<ReadOnlyGraphView graph={graph} />);
    const fetch = screen.getByTestId('graph-node-fetch');
    expect(within(fetch).getByText('Start')).toBeInTheDocument();
    expect(within(fetch).getByText('toolkit.http').className).toContain('text-syn-key');
    expect(within(screen.getByTestId('graph-node-shape')).getByText('transform.set').className).toContain('text-syn-string');
    const done = screen.getByTestId('graph-node-done');
    expect(within(done).getByText('End')).toBeInTheDocument();
    expect(within(done).queryByText('Start')).toBeNull();
  });

  it('shows a URL as a link that opens in a new tab with a safe rel', () => {
    render(<ReadOnlyGraphView graph={graph} />);
    const link = screen.getByRole('link', { name: 'https://example.test/claims/1' });
    expect(link).toHaveAttribute('href', 'https://example.test/claims/1');
    expect(link).toHaveAttribute('target', '_blank');
    expect(link).toHaveAttribute('rel', 'noopener noreferrer');
  });

  it('colours numbers inline and renders expressions in a read-only code block', async () => {
    render(<ReadOnlyGraphView graph={graph} />);
    expect(within(screen.getByTestId('graph-node-fetch')).getByText('3').className).toContain('text-syn-number');
    const block = screen.getByRole('region', { name: 'Fields value (read-only)' });
    expect(block).toHaveAttribute('data-language', 'expression');
    expect(block.textContent).toBe('total = {{nodes.fetch.output.body}}');
  });

  it('lists edges as from → to (condition)', () => {
    render(<ReadOnlyGraphView graph={graph} />);
    const items = screen.getAllByRole('listitem').filter((li) => /→/.test(li.textContent ?? ''));
    expect(items.map((li) => li.textContent)).toEqual(['fetch → shape (OnSuccess)', 'shape → done (Always)']);
  });
});

describe('node type style and property display', () => {
  it('maps unknown node types to the neutral token', () => {
    expect(nodeTypeBadgeClass('something.new')).toContain('text-syn-punct');
  });

  it('decides link, json, expression, language and inline modes', () => {
    expect(describeProperty('Url', 'https://a.test/x')).toEqual({ mode: 'link', href: 'https://a.test/x' });
    expect(describeProperty('Url', 'javascript:alert(1)')).toEqual({ mode: 'inline', kind: 'string' });
    expect(describeProperty('Body', '{"a":1}')).toEqual({ mode: 'code', language: 'json' });
    expect(describeProperty('Body', '{not json')).toEqual({ mode: 'inline', kind: 'string' });
    expect(describeProperty('Message', 'Hi {{nodes.a.output.x}}')).toEqual({ mode: 'code', language: 'expression' });
    expect(describeProperty('Query', 'select 1')).toEqual({ mode: 'code', language: 'sql' });
    expect(describeProperty('Script', 'return 1;')).toEqual({ mode: 'code', language: 'javascript' });
    expect(describeProperty('Note', 'a\nb')).toEqual({ mode: 'code', language: 'text' });
    expect(describeProperty('n', '12')).toEqual({ mode: 'inline', kind: 'number' });
    expect(describeProperty('flag', 'true')).toEqual({ mode: 'inline', kind: 'boolean' });
    expect(describeProperty('x', 'null')).toEqual({ mode: 'inline', kind: 'null' });
  });
});
