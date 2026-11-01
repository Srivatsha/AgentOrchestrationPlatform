/**
 * File: NodePropertyEditor.test.tsx
 * Proves the Input/Config role-grouping and the read-only Output section added on top of
 * getPropertySchema()/getOutputSchema() actually render -- using the real toolkit.http node type
 * (which declares both input/config properties and an output schema) and the real decision node
 * type (which has no output schema at all) as the two cases, rather than a hand-rolled fake
 * definition, so this stays honest to what the shipped node types actually declare.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { NodePropertyEditor } from './NodePropertyEditor';
import { buildToolkitHttpNodeType } from '../../domain/nodeTypes/toolkitHttpNodeType';
import { decisionNodeType } from '../../domain/nodeTypes/decisionNodeType';
import type { GraphNode } from '../../domain/types';

const noop = () => {};

describe('NodePropertyEditor', () => {
  it('groups toolkit.http\'s properties into Input and Config sections, and renders a read-only Output section listing StatusCode/Body', () => {
    const definition = buildToolkitHttpNodeType(['HttpApi']);
    const node: GraphNode = { nodeId: 'n1', nodeType: 'toolkit.http', properties: {} };

    render(
      <NodePropertyEditor
        node={node}
        definition={definition}
        isStart={false}
        onPropertyChange={noop}
        onDisplayNameChange={noop}
        onSetAsStart={noop}
        onDelete={noop}
      />,
    );

    // Input section carries the per-run data fields (Url/Body).
    const inputSection = screen.getByTestId('node-property-input-section');
    expect(inputSection).toHaveTextContent('URL');
    expect(inputSection).toHaveTextContent('Request body');

    // Config section carries the fixed, authored-once fields (Method/Connector/Credential scope).
    const configSection = screen.getByTestId('node-property-config-section');
    expect(configSection).toHaveTextContent('HTTP Method');
    expect(configSection).toHaveTextContent('Connector');
    expect(configSection).toHaveTextContent('Credential scope');

    // Output section is read-only documentation, not an editable control.
    const outputSection = screen.getByTestId('node-property-output-section');
    expect(outputSection).toHaveTextContent('Status code');
    expect(outputSection).toHaveTextContent('Response body');
  });

  it('renders no Output section for a node type with no getOutputSchema (decision)', () => {
    const node: GraphNode = { nodeId: 'n2', nodeType: 'decision', properties: {} };

    render(
      <NodePropertyEditor
        node={node}
        definition={decisionNodeType}
        isStart={false}
        onPropertyChange={noop}
        onDisplayNameChange={noop}
        onSetAsStart={noop}
        onDelete={noop}
      />,
    );

    expect(screen.getByTestId('node-property-input-section')).toHaveTextContent('Field');
    expect(screen.queryByTestId('node-property-output-section')).not.toBeInTheDocument();
  });

  it('calls onPropertyChange when an input field value changes', async () => {
    const definition = buildToolkitHttpNodeType(['HttpApi']);
    const node: GraphNode = { nodeId: 'n1', nodeType: 'toolkit.http', properties: {} };
    const onPropertyChange = vi.fn();

    render(
      <NodePropertyEditor
        node={node}
        definition={definition}
        isStart={false}
        onPropertyChange={onPropertyChange}
        onDisplayNameChange={noop}
        onSetAsStart={noop}
        onDelete={noop}
      />,
    );

    const urlInput = screen.getByLabelText(/URL/);
    fireEvent.change(urlInput, { target: { value: 'https://example.test' } });
    expect(onPropertyChange).toHaveBeenCalledWith('Url', 'https://example.test');
  });
});
