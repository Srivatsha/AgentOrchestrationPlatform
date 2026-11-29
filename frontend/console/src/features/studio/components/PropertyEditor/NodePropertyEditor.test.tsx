/**
 * File: NodePropertyEditor.test.tsx
 * Proves the Input/Config role-grouping and the read-only Output section added on top of
 * getPropertySchema()/getOutputSchema() actually render -- using the real toolkit.http node type
 * (which declares both input/config properties and an output schema) and the real decision node
 * type (which has no output schema at all) as the two cases, rather than a hand-rolled fake
 * definition, so this stays honest to what the shipped node types actually declare.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render as rtlRender, screen, within } from '@testing-library/react';
import type { ReactElement } from 'react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { fakeOperationsClient } from '@/shared/test/agentHubFixtures';
import { NodePropertyEditor } from './NodePropertyEditor';
import { buildToolkitHttpNodeType } from '../../domain/nodeTypes/toolkitHttpNodeType';
import { decisionNodeType } from '../../domain/nodeTypes/decisionNodeType';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { GraphNode, WorkflowGraph } from '../../domain/types';

const noop = () => {};

/** Renders under the client provider the connector/operation picker needs (the sample operations catalog). */
const render = (ui: ReactElement) => rtlRender(<ClientProvider clients={{ connectorOperationsClient: fakeOperationsClient() }}>{ui}</ClientProvider>);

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

    // Config section carries the fixed, authored-once fields (Method/Credential scope).
    const configSection = screen.getByTestId('node-property-config-section');
    expect(configSection).toHaveTextContent('HTTP Method');
    // Connector and Operation are chosen in the picker above the sections (see ConnectorOperationPicker.test.tsx).
    expect(screen.getByTestId('connector-operation-picker')).toBeInTheDocument();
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

  describe('data-flow binding picker', () => {
    const registry = buildNodeTypeRegistry(['HttpApi']);
    const graph: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [
        { nodeId: 'start', nodeType: 'terminal', properties: {} },
        { nodeId: 'fetch', nodeType: 'toolkit.http', properties: { Url: 'https://x' } },
        { nodeId: 'use', nodeType: 'toolkit.http', properties: { Url: '' } },
        { nodeId: 'later', nodeType: 'toolkit.http', properties: { Url: 'https://y' } },
        { nodeId: 'end', nodeType: 'terminal', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'start', toNodeId: 'fetch', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'fetch', toNodeId: 'use', conditionType: 'Always' },
        { edgeId: 'e3', fromNodeId: 'use', toNodeId: 'later', conditionType: 'Always' },
        { edgeId: 'e4', fromNodeId: 'later', toNodeId: 'end', conditionType: 'Always' },
      ],
    };
    const assets: AssetSummary[] = [
      { name: 'ApiBase', projectId: null, assetTypeName: 'Text', valuePreview: 'https://a', credentialTargetType: null, credentialScopeName: null, updatedAt: '' },
      { name: 'ProdKey', projectId: null, assetTypeName: 'Credential', valuePreview: null, credentialTargetType: 'HttpApi', credentialScopeName: 'prod-scope', updatedAt: '' },
    ];
    const useNode: GraphNode = graph.nodes[2];

    const renderEditor = (node: GraphNode, onPropertyChange = vi.fn()) => {
      render(
        <NodePropertyEditor
          node={node}
          definition={registry.get(node.nodeType)}
          isStart={false}
          onPropertyChange={onPropertyChange}
          onDisplayNameChange={noop}
          onSetAsStart={noop}
          onDelete={noop}
          graph={graph}
          registry={registry}
          assets={assets}
        />,
      );
      return onPropertyChange;
    };

    it('lists only upstream outputs (never a later node), by real field names, and inserts the chosen binding', () => {
      const onPropertyChange = renderEditor(useNode);

      fireEvent.click(screen.getAllByRole('button', { name: 'Insert binding' })[0]);
      const menu = screen.getByTestId('binding-picker-menu');

      expect(within(menu).getByTestId('binding-source-fetch')).toBeInTheDocument();
      expect(within(menu).queryByTestId('binding-source-later')).not.toBeInTheDocument();
      expect(within(menu).queryByTestId('binding-source-use')).not.toBeInTheDocument();

      fireEvent.click(within(within(menu).getByTestId('binding-source-fetch')).getByRole('menuitem', { name: /^body/ }));
      expect(onPropertyChange).toHaveBeenCalledWith('Url', '{{nodes.fetch.output.body}}');
    });

    it('offers non-credential assets only, and never a credential asset, in the picker', () => {
      const onPropertyChange = renderEditor(useNode);
      fireEvent.click(screen.getAllByRole('button', { name: 'Insert binding' })[0]);
      const menu = screen.getByTestId('binding-picker-menu');

      expect(within(menu).getByRole('menuitem', { name: /ApiBase/ })).toBeInTheDocument();
      expect(within(menu).queryByRole('menuitem', { name: /ProdKey/ })).not.toBeInTheDocument();

      fireEvent.click(within(menu).getByRole('menuitem', { name: /ApiBase/ }));
      expect(onPropertyChange).toHaveBeenCalledWith('Url', '{{assets.ApiBase}}');
    });

    it('lets a Credential asset be chosen only in the credential scope field, storing just its scope name', () => {
      const onPropertyChange = renderEditor(useNode);

      fireEvent.change(screen.getByLabelText('Credential asset'), { target: { value: 'ProdKey' } });
      expect(onPropertyChange).toHaveBeenCalledWith('ScopeName', 'prod-scope');
    });

    it('does not offer item/index/count outside a loop, and keeps raw typing possible', () => {
      const onPropertyChange = renderEditor(useNode);
      fireEvent.click(screen.getAllByRole('button', { name: 'Insert binding' })[0]);
      expect(screen.queryByRole('region', { name: 'Loop item' })).not.toBeInTheDocument();

      fireEvent.change(screen.getByLabelText(/URL/), { target: { value: 'https://x/{{input.id}}' } });
      expect(onPropertyChange).toHaveBeenCalledWith('Url', 'https://x/{{input.id}}');
    });

    it('shows binding problems for the selected node, including a credential asset used as a value', () => {
      renderEditor({ ...useNode, properties: { Url: '{{nodes.later.output.body}} {{assets.ProdKey}} {{assets.Nope}}' } });
      const problems = screen.getByTestId('node-binding-issues');
      expect(problems).toHaveTextContent(/no path leading to/);
      expect(problems).toHaveTextContent(/Credential asset/);
      expect(problems).toHaveTextContent(/"Nope".*not found/);
    });

    it('gives the decision Field a picker that replaces the whole value with one binding', () => {
      const decisionGraph: WorkflowGraph = {
        ...graph,
        nodes: [...graph.nodes, { nodeId: 'dec', nodeType: 'decision', properties: { Field: 'old' } }],
        edges: [...graph.edges, { edgeId: 'e5', fromNodeId: 'fetch', toNodeId: 'dec', conditionType: 'Always' }],
      };
      const onPropertyChange = vi.fn();
      render(
        <NodePropertyEditor
          node={decisionGraph.nodes[5]}
          definition={registry.get('decision')}
          isStart={false}
          onPropertyChange={onPropertyChange}
          onDisplayNameChange={noop}
          onSetAsStart={noop}
          onDelete={noop}
          graph={decisionGraph}
          registry={registry}
          assets={assets}
        />,
      );
      fireEvent.click(screen.getByRole('button', { name: 'Insert binding' }));
      fireEvent.click(within(screen.getByTestId('binding-source-fetch')).getByRole('menuitem', { name: /^statusCode/ }));
      expect(onPropertyChange).toHaveBeenCalledWith('Field', '{{nodes.fetch.output.statusCode}}');
    });
  });
});

describe('NodePropertyEditor: Continue if this step fails', () => {
  it('renders an unchecked checkbox by default and stores the string "true" or "false"', () => {
    const onChange = vi.fn();
    const node: GraphNode = { nodeId: 'n1', nodeType: 'toolkit.http', properties: {} };
    render(<NodePropertyEditor node={node} definition={buildToolkitHttpNodeType(['HttpApi'])} isStart={false} onPropertyChange={onChange} onDisplayNameChange={noop} onSetAsStart={noop} onDelete={noop} />);
    const box = screen.getByRole('checkbox', { name: 'Continue if this step fails' });
    expect(box).not.toBeChecked();
    expect(screen.getByText(/the run carries on/i)).toBeInTheDocument();
    fireEvent.click(box);
    expect(onChange).toHaveBeenCalledWith('ContinueOnFailure', 'true');
  });

  it('shows the box checked when the stored value is "true" and clears it to "false"', () => {
    const onChange = vi.fn();
    const node: GraphNode = { nodeId: 'n1', nodeType: 'toolkit.http', properties: { ContinueOnFailure: 'true' } };
    render(<NodePropertyEditor node={node} definition={buildToolkitHttpNodeType(['HttpApi'])} isStart={false} onPropertyChange={onChange} onDisplayNameChange={noop} onSetAsStart={noop} onDelete={noop} />);
    const box = screen.getByRole('checkbox', { name: 'Continue if this step fails' });
    expect(box).toBeChecked();
    fireEvent.click(box);
    expect(onChange).toHaveBeenCalledWith('ContinueOnFailure', 'false');
  });
});

describe('NodePropertyEditor: Retry after a browser crash (agent step)', () => {
  const agentDefinition = buildNodeTypeRegistry(['HttpApi']).get('agent.invoke')!;

  it('renders an unchecked checkbox with the hint and stores "true" when ticked', () => {
    const onChange = vi.fn();
    const node: GraphNode = { nodeId: 'a1', nodeType: 'agent.invoke', properties: {} };
    render(<NodePropertyEditor node={node} definition={agentDefinition} isStart={false} onPropertyChange={onChange} onDisplayNameChange={noop} onSetAsStart={noop} onDelete={noop} />);
    const box = screen.getByRole('checkbox', { name: 'Retry after a browser crash, even after a click' });
    expect(box).not.toBeChecked();
    expect(screen.getByText(/sign-in clicks count as submitting/i)).toBeInTheDocument();
    expect(screen.getByText(/only matters when Max attempts is above 1/i)).toBeInTheDocument();
    fireEvent.click(box);
    expect(onChange).toHaveBeenCalledWith('RetryAfterBrowserCrash', 'true');
  });

  it('shows the box checked when the stored value is "true" and clears it to "false"', () => {
    const onChange = vi.fn();
    const node: GraphNode = { nodeId: 'a1', nodeType: 'agent.invoke', properties: { RetryAfterBrowserCrash: 'true' } };
    render(<NodePropertyEditor node={node} definition={agentDefinition} isStart={false} onPropertyChange={onChange} onDisplayNameChange={noop} onSetAsStart={noop} onDelete={noop} />);
    const box = screen.getByRole('checkbox', { name: 'Retry after a browser crash, even after a click' });
    expect(box).toBeChecked();
    fireEvent.click(box);
    expect(onChange).toHaveBeenCalledWith('RetryAfterBrowserCrash', 'false');
  });
});
