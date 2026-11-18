// File: ToolRunEditor.test.tsx
// Proves the Studio editor for a tool.run node (build-run-tool-step) against a faked IToolCatalogClient: the tool picker lists
// only live tools and lets only a Published version be chosen (never "latest"); choosing another tool clears the version; a
// newer Published version gets a notice and an explicit Switch (the pin never moves by itself); a draft, missing or archived
// pin is called out; a 403 and a failed read have their own wording; the argument fields are generated from the tool's input
// schema (fixed parameters left out) and write back into the Arguments lines; a binding can be inserted; problems in the lines
// are shown; and the property editor renders all of it through the schema's picker hints.

import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { fakeToolClient, TOOL_ID, TOOL_SUMMARY, TOOL_V1, TOOL_V2, toolVersion } from '@/shared/test/agentHubFixtures';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import { toolRunNodeType } from '../../domain/nodeTypes/toolRunNodeType';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { NodePropertyEditor } from './NodePropertyEditor';
import { ToolPinPicker } from './ToolPinPicker';

const V3 = '44444444-4444-4444-4444-444444444443';
const SCHEMA = JSON.stringify({
  type: 'object',
  required: ['status'],
  properties: { status: { type: 'string', enum: ['open', 'closed'] }, page_size: { type: 'integer' }, include_totals: { type: 'boolean' }, customer: { type: 'string' }, filter: { type: 'object' } },
});

/** Versions: v1 Published, v2 Draft, v3 Published (newer than v1). */
function versions(): ToolVersionDefinition[] {
  return [
    toolVersion({ toolVersionId: TOOL_V1, versionNumber: 1, inputSchemaJson: SCHEMA }),
    toolVersion({ toolVersionId: TOOL_V2, versionNumber: 2, status: 'Draft', publishedAt: null, publishedBy: null }),
    toolVersion({ toolVersionId: V3, versionNumber: 3, inputSchemaJson: SCHEMA, sideEffect: 'Write' }),
  ];
}

/** A client over those versions. */
function client(overrides: Parameters<typeof fakeToolClient>[0] = {}) {
  const all = versions();
  return fakeToolClient({
    getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: all }),
    getToolVersion: vi.fn(async (id: string) => {
      const found = all.find((v) => v.toolVersionId === id);
      if (!found) throw new ApiError('gone', 404, 'not-found');
      return found;
    }),
    ...overrides,
  });
}

/** A tool.run node with the given properties. */
function nodeWith(properties: Record<string, string> = {}): GraphNode {
  return { nodeId: 'n1', nodeType: 'tool.run', properties };
}

describe('ToolPinPicker', () => {
  it('lists live tools only and offers only Published versions, never latest', async () => {
    const archived = { ...TOOL_SUMMARY, toolId: 'x', name: 'old_tool', isArchived: true };
    const c = client({ listTools: vi.fn().mockResolvedValue([TOOL_SUMMARY, archived]) });
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID })} toolCatalog={c} onPropertyChange={() => {}} />);
    const toolSelect = await screen.findByLabelText(/^Tool \*$/);
    await waitFor(() => expect(within(toolSelect).getByRole('option', { name: 'lookup_order' })).toBeInTheDocument());
    expect(within(toolSelect).queryByRole('option', { name: 'old_tool' })).not.toBeInTheDocument();
    const versionSelect = await screen.findByLabelText(/Tool version/);
    await waitFor(() => expect(within(versionSelect).getByRole('option', { name: 'v1 - Published' })).toBeEnabled());
    expect(within(versionSelect).getByRole('option', { name: 'v2 - Draft (not selectable)' })).toBeDisabled();
    expect(within(versionSelect).queryByRole('option', { name: /latest/i })).not.toBeInTheDocument();
  });

  it('clears the pinned version when another tool is chosen', async () => {
    const onChange = vi.fn();
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: TOOL_V1 })} toolCatalog={client()} onPropertyChange={onChange} />);
    const toolSelect = await screen.findByLabelText(/^Tool \*$/);
    await waitFor(() => expect(within(toolSelect).getByRole('option', { name: 'lookup_order' })).toBeInTheDocument());
    fireEvent.change(toolSelect, { target: { value: '' } });
    expect(onChange).toHaveBeenCalledWith('ToolId', '');
    expect(onChange).toHaveBeenCalledWith('ToolVersionId', '');
  });

  it('passes the selected project to the tool list', async () => {
    const c = client();
    render(<ToolPinPicker node={nodeWith()} toolCatalog={c} projectId="p1" onPropertyChange={() => {}} />);
    await waitFor(() => expect(c.listTools).toHaveBeenCalledWith({ projectId: 'p1' }));
  });

  it('shows a newer Published version as a notice and moves the pin only when Switch is chosen', async () => {
    const onChange = vi.fn();
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: TOOL_V1 })} toolCatalog={client()} onPropertyChange={onChange} />);
    const notice = await screen.findByTestId('tool-newer-version');
    expect(notice).toHaveTextContent('v3');
    expect(notice).toHaveTextContent('stays on v1');
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.click(within(notice).getByRole('button', { name: 'Switch to v3' }));
    expect(onChange).toHaveBeenCalledWith('ToolVersionId', V3);
  });

  it('shows no newer-version notice on the newest Published version', async () => {
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: V3 })} toolCatalog={client()} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-pin-status')).toHaveTextContent('Pinned to lookup_order v3 (Published)');
    expect(screen.queryByTestId('tool-newer-version')).not.toBeInTheDocument();
    expect(screen.getByTestId('tool-side-effect')).toHaveTextContent('Write tool');
  });

  it('calls out a Draft pin, a missing pin and an archived tool', async () => {
    const { unmount } = render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: TOOL_V2 })} toolCatalog={client()} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-pin-status')).toHaveTextContent('not Published');
    unmount();
    const missing = render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: '99999999-9999-9999-9999-999999999999' })} toolCatalog={client()} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-pin-status')).toHaveTextContent('not found');
    missing.unmount();
    const archivedClient = client({ getTool: vi.fn().mockResolvedValue({ tool: { ...TOOL_SUMMARY, isArchived: true }, versions: versions() }) });
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID, ToolVersionId: TOOL_V1 })} toolCatalog={archivedClient} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-pin-status')).toHaveTextContent('archived');
  });

  it('says there is nothing to pin when there are no tools, and when a tool has no Published version', async () => {
    const empty = render(<ToolPinPicker node={nodeWith()} toolCatalog={client({ listTools: vi.fn().mockResolvedValue([]) })} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-picker-empty')).toBeInTheDocument();
    empty.unmount();
    const draftOnly = client({ getTool: vi.fn().mockResolvedValue({ tool: TOOL_SUMMARY, versions: [versions()[1]] }) });
    render(<ToolPinPicker node={nodeWith({ ToolId: TOOL_ID })} toolCatalog={draftOnly} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-picker-no-published')).toBeInTheDocument();
  });

  it('explains a 403 without Retry, and offers Retry for another failure', async () => {
    const forbidden = render(<ToolPinPicker node={nodeWith()} toolCatalog={client({ listTools: vi.fn().mockRejectedValue(new ApiError('no', 403, 'forbidden')) })} onPropertyChange={() => {}} />);
    const alert = await screen.findByTestId('tool-picker-error');
    expect(alert).toHaveTextContent('permission to view tools');
    expect(within(alert).queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
    forbidden.unmount();
    const listTools = vi.fn().mockRejectedValueOnce(new ApiError('boom', 500, 'unknown')).mockResolvedValue([TOOL_SUMMARY]);
    render(<ToolPinPicker node={nodeWith()} toolCatalog={client({ listTools })} onPropertyChange={() => {}} />);
    expect(await screen.findByTestId('tool-picker-error')).toHaveTextContent('could not be read');
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(screen.queryByTestId('tool-picker-error')).not.toBeInTheDocument());
    expect(listTools).toHaveBeenCalledTimes(2);
  });
});

/** The property editor over a stateful node, so a field edit shows in the lines text. */
function Host({ initial, toolCatalog }: { initial: Record<string, string>; toolCatalog: ReturnType<typeof client> }) {
  const [node, setNode] = useState<GraphNode>(nodeWith(initial));
  const graph: WorkflowGraph = {
    startNodeId: 'start',
    nodes: [{ nodeId: 'start', nodeType: 'toolkit.http', properties: {} }, node],
    edges: [{ edgeId: 'e1', fromNodeId: 'start', toNodeId: 'n1', conditionType: 'Always' }],
  };
  return (
    <NodePropertyEditor
      node={node}
      definition={toolRunNodeType}
      isStart={false}
      graph={graph}
      registry={buildNodeTypeRegistry(['HttpApi'])}
      toolCatalog={toolCatalog}
      onPropertyChange={(key, value) => setNode((n) => ({ ...n, properties: { ...n.properties, [key]: value } }))}
      onDisplayNameChange={() => {}}
      onSetAsStart={() => {}}
      onDelete={() => {}}
    />
  );
}

describe('tool.run in the property editor', () => {
  const pinned = { ToolId: TOOL_ID, ToolVersionId: TOOL_V1 };

  it('renders the pickers and the generated argument fields from the tool schema', async () => {
    render(<Host initial={pinned} toolCatalog={client()} />);
    expect(screen.getByTestId('tool-pin-picker')).toBeInTheDocument();
    const status = await screen.findByTestId('tool-arg-status');
    expect(within(status).getByRole('combobox')).toBeInTheDocument();
    expect(screen.getByTestId('tool-arg-page_size')).toBeInTheDocument();
    expect(within(screen.getByTestId('tool-arg-include_totals')).getByRole('option', { name: 'true' })).toBeInTheDocument();
    expect(screen.getByTestId('tool-arg-status')).toHaveTextContent('*');
    expect(screen.getByTestId('tool-arguments-unsupported')).toHaveTextContent('filter');
    expect(screen.getByLabelText('Max records (optional)')).toBeInTheDocument();
  });

  it('writes each field into its own Arguments line and removes the line when cleared', async () => {
    render(<Host initial={pinned} toolCatalog={client()} />);
    const status = within(await screen.findByTestId('tool-arg-status')).getByRole('combobox');
    fireEvent.change(status, { target: { value: 'open' } });
    fireEvent.change(within(screen.getByTestId('tool-arg-page_size')).getByRole('textbox'), { target: { value: '25' } });
    const lines = screen.getByLabelText('Arguments as lines') as HTMLTextAreaElement;
    expect(lines.value).toBe('status = open\npage_size = 25');
    fireEvent.change(within(screen.getByTestId('tool-arg-page_size')).getByRole('textbox'), { target: { value: '' } });
    expect(lines.value).toBe('status = open');
  });

  it('inserts a binding into an argument from the binding picker', async () => {
    render(<Host initial={pinned} toolCatalog={client()} />);
    const field = await screen.findByTestId('tool-arg-customer');
    fireEvent.click(within(field).getByRole('button', { name: 'Insert binding' }));
    fireEvent.change(screen.getByLabelText('Input field path'), { target: { value: 'customer' } });
    fireEvent.click(screen.getByRole('menuitem', { name: 'Insert' }));
    const lines = screen.getByLabelText('Arguments as lines') as HTMLTextAreaElement;
    expect(lines.value).toBe('customer = {{input.customer}}');
  });

  it('keeps a typed binding visible in a choice field as a bound option', async () => {
    render(<Host initial={{ ...pinned, Arguments: 'status = {{input.status}}' }} toolCatalog={client()} />);
    const status = within(await screen.findByTestId('tool-arg-status')).getByRole('combobox') as HTMLSelectElement;
    expect(status.value).toBe('{{input.status}}');
    expect(within(status).getByRole('option', { name: 'Bound: {{input.status}}' })).toBeInTheDocument();
  });

  it('shows problems: an unknown name, a fixed parameter, a missing required input, bad lines', async () => {
    const fixedClient = client({ getToolVersion: vi.fn().mockResolvedValue(toolVersion({ inputSchemaJson: SCHEMA, fixedParametersJson: '{"page_size":25}' })) });
    render(<Host initial={{ ...pinned, Arguments: 'bogus = 1\npage_size = 5' }} toolCatalog={fixedClient} />);
    const problems = await screen.findByTestId('tool-arguments-problems');
    expect(problems).toHaveTextContent('"bogus" is not an input of this tool version');
    expect(problems).toHaveTextContent('"page_size" is fixed by the tool and cannot be set here');
    expect(problems).toHaveTextContent('Required input "status" has no value');
    expect(screen.queryByTestId('tool-arg-page_size')).not.toBeInTheDocument();
    expect(screen.getByTestId('tool-arguments-fixed')).toHaveTextContent('page_size');
    fireEvent.change(screen.getByLabelText('Arguments as lines'), { target: { value: 'not a line' } });
    expect(screen.getByTestId('tool-arguments-problems')).toHaveTextContent("expected 'name = value'");
  });

  it('stays usable when the pinned version is missing or cannot be read', async () => {
    const missing = render(<Host initial={{ ToolId: TOOL_ID, ToolVersionId: '99999999-9999-9999-9999-999999999999' }} toolCatalog={client()} />);
    expect(await screen.findByTestId('tool-arguments-missing')).toBeInTheDocument();
    expect(screen.getByLabelText('Arguments as lines')).toBeInTheDocument();
    missing.unmount();
    render(<Host initial={pinned} toolCatalog={client({ getToolVersion: vi.fn().mockRejectedValue(new ApiError('boom', 500, 'unknown')) })} />);
    expect(await screen.findByTestId('tool-arguments-error')).toBeInTheDocument();
  });

  it('asks for a pinned version before showing fields', () => {
    render(<Host initial={{}} toolCatalog={client()} />);
    expect(screen.getByTestId('tool-arguments-editor')).toHaveTextContent('Pin a tool version');
    expect(screen.queryByTestId('tool-arg-status')).not.toBeInTheDocument();
  });

  it('falls back to plain text boxes without a tool catalog', () => {
    render(<NodePropertyEditor node={nodeWith({})} definition={toolRunNodeType} isStart={false} onPropertyChange={() => {}} onDisplayNameChange={() => {}} onSetAsStart={() => {}} onDelete={() => {}} />);
    expect(screen.queryByTestId('tool-pin-picker')).not.toBeInTheDocument();
    expect(screen.getByLabelText(/^Tool \*$/)).toBeInTheDocument();
    expect(screen.getByLabelText(/Tool version/)).toBeInTheDocument();
  });
});
