/**
 * File: AgentContractsEditor.test.tsx
 * Component tests for the typed agent contracts in the Studio config drawer (build-agent-contracts): the typed binding picker
 * (field paths built from an upstream agent's output schema, the flat list when the schema is unknown or the agent has none),
 * the typed agent input rows (one per input property, required and type shown, binding or literal, Optional, Edit as JSON,
 * schema-less agents keep Task input), and the Map Data node editor (Mapping JSON with syntax message and insert helper, the
 * output schema editor, and typed paths of a Map Data node offered downstream).
 */
import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { AgentContract } from '../../domain/nodeTypes/INodeTypeDefinition';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { AgentInputEditor } from './AgentInputEditor';
import { BindingPicker } from './BindingPicker';
import { NodePropertyEditor } from './NodePropertyEditor';

const AGENT = '11111111-1111-1111-1111-111111111111';
const V_EXTRACT = '22222222-2222-2222-2222-222222222221';
const V_VALIDATE = '22222222-2222-2222-2222-222222222222';
const V_PLAIN = '22222222-2222-2222-2222-222222222223';

const EXTRACT_OUT = JSON.stringify({ type: 'object', required: ['total'], properties: { vendorName: { type: 'string' }, total: { type: 'number' }, lines: { type: 'array', items: { type: 'object', properties: { amount: { type: 'number' } } } } } });
const VALIDATE_IN = JSON.stringify({
  type: 'object',
  required: ['vendor'],
  properties: { vendor: { type: 'string', description: 'The vendor name' }, total: { type: 'number' }, currency: { type: 'string', enum: ['USD', 'EUR'] } },
});

const contracts = new Map<string, AgentContract>([
  [V_EXTRACT, { inputSchemaJson: null, outputSchemaJson: EXTRACT_OUT }],
  [V_VALIDATE, { inputSchemaJson: VALIDATE_IN, outputSchemaJson: null }],
  [V_PLAIN, { inputSchemaJson: null, outputSchemaJson: null }],
]);
const registry = buildNodeTypeRegistry(['HttpApi']);

const extract: GraphNode = { nodeId: 'extract', nodeType: 'agent.invoke', displayName: 'Extract', properties: { AgentId: AGENT, AgentVersionId: V_EXTRACT } };
const validate = (properties: Record<string, string> = {}): GraphNode => ({ nodeId: 'validate', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_VALIDATE, ...properties } });
const graphOf = (...nodes: GraphNode[]): WorkflowGraph => ({
  startNodeId: nodes[0].nodeId,
  nodes,
  edges: nodes.slice(1).map((n, i) => ({ edgeId: `e${i}`, fromNodeId: nodes[i].nodeId, toNodeId: n.nodeId, conditionType: 'Always' as const })),
});

/** Opens the binding menu. */
const openPicker = () => fireEvent.click(screen.getByRole('button', { name: 'Insert binding' }));

describe('typed binding picker', () => {
  it('offers the typed envelope and result paths of an upstream agent whose output schema is known', () => {
    render(<BindingPicker graph={graphOf(extract, validate())} registry={registry} nodeId="validate" contracts={contracts} describedBy="x" onInsert={vi.fn()} />);
    openPicker();
    const source = screen.getByTestId('binding-source-extract');
    for (const path of ['status', 'summary', 'confidence', 'artifacts[0].ref', 'result.vendorName', 'result.total', 'result.lines[0].amount']) {
      expect(within(source).getByTestId(`binding-path-extract-${path}`)).toBeInTheDocument();
    }
    expect(within(source).getByTestId('binding-path-extract-result.total')).toHaveTextContent('number, required');
    expect(within(source).queryByTestId('binding-path-extract-text')).toBeNull();
  });

  it('inserts the full binding text for a picked path', () => {
    const onInsert = vi.fn();
    render(<BindingPicker graph={graphOf(extract, validate())} registry={registry} nodeId="validate" contracts={contracts} describedBy="x" onInsert={onInsert} />);
    openPicker();
    fireEvent.click(screen.getByTestId('binding-path-extract-result.lines[0].amount'));
    expect(onInsert).toHaveBeenCalledWith('{{nodes.extract.output.result.lines[0].amount}}');
  });

  it('offers text and the envelope fields for an agent without an output schema', () => {
    const plain: GraphNode = { nodeId: 'chat', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_PLAIN } };
    render(<BindingPicker graph={graphOf(plain, validate())} registry={registry} nodeId="validate" contracts={contracts} describedBy="x" onInsert={vi.fn()} />);
    openPicker();
    const source = screen.getByTestId('binding-source-chat');
    expect(within(source).getByTestId('binding-path-chat-text')).toBeInTheDocument();
    expect(within(source).getByTestId('binding-path-chat-status')).toBeInTheDocument();
  });

  it('falls back to the documented flat fields when the schema is not known', () => {
    render(<BindingPicker graph={graphOf(extract, validate())} registry={registry} nodeId="validate" describedBy="x" onInsert={vi.fn()} />);
    openPicker();
    const source = screen.getByTestId('binding-source-extract');
    expect(within(source).queryByTestId('binding-path-extract-result.total')).toBeNull();
    expect(within(source).getByRole('menuitem', { name: /^status/ })).toBeInTheDocument();
    expect(within(source).getByRole('menuitem', { name: /^result/ })).toBeInTheDocument();
  });

  it('offers the declared output schema fields of an upstream Map Data node', () => {
    const map: GraphNode = {
      nodeId: 'map',
      nodeType: 'data.transform',
      properties: { Mapping: '{"subject":{"total":"{{nodes.extract.output.result.total}}"}}', OutputSchemaJson: JSON.stringify({ type: 'object', properties: { subject: { type: 'object', properties: { total: { type: 'number' } } } } }) },
    };
    render(<BindingPicker graph={graphOf(extract, map, validate())} registry={registry} nodeId="validate" contracts={contracts} describedBy="x" onInsert={vi.fn()} />);
    openPicker();
    expect(within(screen.getByTestId('binding-source-map')).getByTestId('binding-path-map-subject.total')).toHaveTextContent('number');
  });
});

describe('AgentInputEditor (typed input rows)', () => {
  /** Renders the editor on a node with the given InputBindings and returns the change spy. */
  function mount(inputBindings: string | undefined) {
    const onPropertyChange = vi.fn();
    const node = validate(inputBindings === undefined ? {} : { InputBindings: inputBindings });
    render(<AgentInputEditor node={node} inputSchemaJson={VALIDATE_IN} onPropertyChange={onPropertyChange} graph={graphOf(extract, node)} registry={registry} contracts={contracts} />);
    return onPropertyChange;
  }

  it('shows one row per input property with its type and a star on required ones', () => {
    mount(undefined);
    const vendor = screen.getByTestId('agent-input-vendor');
    expect(vendor).toHaveTextContent('vendor');
    expect(vendor).toHaveTextContent('(string)');
    expect(within(vendor).getByLabelText('required')).toBeInTheDocument();
    expect(within(screen.getByTestId('agent-input-total')).queryByLabelText('required')).toBeNull();
    expect(screen.getByTestId('agent-input-total')).toHaveTextContent('(number)');
    expect(screen.getByText('The vendor name')).toBeInTheDocument();
  });

  it('writes a literal into InputBindings, typing a number field as a number', () => {
    const onChange = mount(undefined);
    fireEvent.change(screen.getByLabelText(/^total/), { target: { value: '12.5' } });
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.calls[0][0]).toBe('InputBindings');
    expect(JSON.parse(onChange.mock.calls[0][1] as string)).toEqual({ total: 12.5 });
  });

  it('writes a picked binding for a row, replacing its value and keeping the binding as text', () => {
    const onChange = mount('{"vendor":"old"}');
    const row = screen.getByTestId('agent-input-total');
    fireEvent.click(within(row).getByRole('button', { name: 'Insert binding' }));
    fireEvent.click(within(row).getByTestId('binding-path-extract-result.total'));
    expect(JSON.parse(onChange.mock.calls[0][1] as string)).toEqual({ vendor: 'old', total: '{{nodes.extract.output.result.total}}' });
  });

  it('shows stored values, Optional for a wrapped value, and offers Optional only for a non-required field', () => {
    mount('{"vendor":"ACME","currency":{"$optional":"{{input.currency}}"}}');
    expect((screen.getByLabelText(/^vendor/) as HTMLInputElement).value).toBe('ACME');
    expect(within(screen.getByTestId('agent-input-vendor')).queryByRole('checkbox')).toBeNull();
    const total = within(screen.getByTestId('agent-input-total')).getByRole('checkbox');
    expect(total).toBeDisabled();
  });

  it('turns Optional on by wrapping the value, and draws an enum field as a choice', () => {
    const onChange = mount('{"total":"{{nodes.extract.output.result.total}}"}');
    const checkbox = within(screen.getByTestId('agent-input-total')).getByRole('checkbox');
    fireEvent.click(checkbox);
    expect(JSON.parse(onChange.mock.calls[0][1] as string)).toEqual({ total: { $optional: '{{nodes.extract.output.result.total}}' } });
    const currency = screen.getByLabelText(/^currency/) as HTMLSelectElement;
    expect(within(currency).getAllByRole('option').map((o) => o.textContent)).toEqual(['— not set —', 'USD', 'EUR']);
  });

  it('switches to the JSON text with Edit as JSON, and back', () => {
    const onChange = mount('{"vendor":"ACME"}');
    fireEvent.click(screen.getByRole('button', { name: 'Edit as JSON' }));
    const box = screen.getByLabelText('Input fields as JSON') as HTMLTextAreaElement;
    expect(box.value).toBe('{"vendor":"ACME"}');
    fireEvent.change(box, { target: { value: '{"vendor":"B"}' } });
    expect(onChange).toHaveBeenCalledWith('InputBindings', '{"vendor":"B"}');
    fireEvent.click(screen.getByRole('button', { name: 'Edit as fields' }));
    expect(screen.getByTestId('agent-input-vendor')).toBeInTheDocument();
  });

  it('shows the JSON with a message, and disables the field view, while the text is not a JSON object', () => {
    mount('{broken');
    expect(screen.getByTestId('agent-input-json-error')).toHaveTextContent(/not valid JSON/);
    expect(screen.getByLabelText('Input fields as JSON')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit as fields' })).toBeDisabled();
  });

  it('lists a key the schema does not declare instead of silently keeping it', () => {
    mount('{"vendor":"A","stray":1}');
    expect(screen.getByTestId('agent-input-undeclared')).toHaveTextContent('stray');
  });
});

describe('the agent step in the property editor', () => {
  /** Renders the real property editor for an agent node. */
  function mount(node: GraphNode, map: Map<string, AgentContract> | undefined) {
    return render(
      <NodePropertyEditor
        node={node}
        definition={registry.get('agent.invoke')}
        isStart={false}
        onPropertyChange={vi.fn()}
        onDisplayNameChange={vi.fn()}
        onSetAsStart={vi.fn()}
        onDelete={vi.fn()}
        graph={graphOf(extract, node)}
        registry={registry}
        agentContracts={map}
      />,
    );
  }

  it('shows the typed input rows and hides Task input when the pinned version has an input schema', () => {
    mount(validate(), contracts);
    expect(screen.getByTestId('agent-input-editor')).toBeInTheDocument();
    expect(screen.queryByLabelText(/Task input/)).toBeNull();
  });

  it('keeps Task input, with no typed rows, for a schema-less agent', () => {
    const plain: GraphNode = { nodeId: 'chat', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_PLAIN } };
    mount(plain, contracts);
    expect(screen.queryByTestId('agent-input-editor')).toBeNull();
    expect(screen.getByLabelText(/Task input/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/Input fields/)).toBeNull();
  });

  it('keeps Task input when the contract is not known, and shows existing InputBindings as JSON text', () => {
    mount(validate({ InputBindings: '{"vendor":"A"}' }), undefined);
    expect(screen.queryByTestId('agent-input-editor')).toBeNull();
    expect(screen.getByLabelText(/Task input/)).toBeInTheDocument();
    expect((screen.getByLabelText(/Input fields/) as HTMLTextAreaElement).value).toBe('{"vendor":"A"}');
  });
});

describe('the Map Data node in the property editor', () => {
  /** Renders the real property editor for a Map Data node. */
  function mount(properties: Record<string, string>, onPropertyChange = vi.fn()) {
    const node: GraphNode = { nodeId: 'map', nodeType: 'data.transform', properties };
    render(
      <NodePropertyEditor
        node={node}
        definition={registry.get('data.transform')}
        isStart={false}
        onPropertyChange={onPropertyChange}
        onDisplayNameChange={vi.fn()}
        onSetAsStart={vi.fn()}
        onDelete={vi.fn()}
        graph={graphOf(extract, node)}
        registry={registry}
        agentContracts={contracts}
      />,
    );
    return onPropertyChange;
  }

  it('shows Mapping as a JSON editor with an insert-binding helper that inserts at the caret and uses the typed paths', () => {
    const onChange = mount({ Mapping: '{"total": }' });
    const box = screen.getByLabelText(/^Mapping/) as HTMLTextAreaElement;
    box.setSelectionRange(10, 10);
    fireEvent.click(screen.getByRole('button', { name: 'Insert binding' }));
    fireEvent.click(screen.getByTestId('binding-path-extract-result.total'));
    expect(onChange).toHaveBeenCalledWith('Mapping', '{"total": {{nodes.extract.output.result.total}}}');
  });

  it('shows a syntax message for a Mapping that is not JSON', () => {
    mount({ Mapping: '{oops' });
    expect(screen.getByTestId('prop-map-Mapping-json-problem')).toHaveTextContent(/not valid JSON/);
  });

  it('shows no message for a valid Mapping', () => {
    mount({ Mapping: '{"a":"{{nodes.extract.output.result.total}}"}' });
    expect(screen.queryByTestId('prop-map-Mapping-json-problem')).toBeNull();
  });

  it('edits the optional output schema with the schema editor (form and JSON), writing the schema text back', () => {
    const onChange = mount({ Mapping: '{}' });
    expect(screen.getByTestId('prop-map-OutputSchemaJson-editor')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add a field' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'total' } });
    const [key, text] = onChange.mock.calls[onChange.mock.calls.length - 1] as [string, string];
    expect(key).toBe('OutputSchemaJson');
    expect(JSON.parse(text)).toEqual({ type: 'object', properties: { total: { type: 'string' } } });
  });

  it('lists the node output as the Mapping keys', () => {
    mount({ Mapping: '{"subject":{"a":1},"rules":["x"]}' });
    const output = screen.getByTestId('node-property-output-section');
    expect(output).toHaveTextContent('subject');
    expect(output).toHaveTextContent('object');
    expect(output).toHaveTextContent('rules');
    expect(output).toHaveTextContent('array');
  });
});
