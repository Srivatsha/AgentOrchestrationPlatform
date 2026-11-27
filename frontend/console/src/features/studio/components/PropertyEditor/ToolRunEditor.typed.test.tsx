// File: ToolRunEditor.typed.test.tsx
// Added 2026-11-27 (build-project-connections-b, D8). Proves the Run tool step's inputs for a connection-backed tool (a query): each input reads
// `@name` with its type in words and "required"; a literal that the server would refuse (whole number, number, true or false) gets an inline
// warning with the server's exact rules, a {{binding}} never does; under Output the line reads `sample (<declared columns>)` from the pinned
// definition version's operation, or just `sample` with a note when the manifest is not available. A tool that is not connection-backed keeps
// its plain `name *` labels.

import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fakeToolClient, TOOL_ID, TOOL_V1, toolVersion } from '@/shared/test/agentHubFixtures';
import { TOOL_ARGUMENTS_KEY } from '../../domain/nodeTypes/toolRunNodeType';
import type { GraphNode } from '../../domain/types';
import { ToolArgumentsEditor } from './ToolArgumentsEditor';

const SCHEMA = JSON.stringify({
  type: 'object',
  required: ['vendorId'],
  properties: {
    vendorId: { type: 'integer' },
    minAmount: { type: 'number' },
    onlyOpen: { type: 'boolean' },
    since: { type: 'string', format: 'date' },
    at: { type: 'string', format: 'date-time' },
    ref: { type: 'string', format: 'uuid' },
    name: { type: 'string' },
  },
});
const MANIFEST = JSON.stringify({ operations: [{ key: 'open_invoices', columns: [{ name: 'InvoiceId', type: 'int' }, { name: 'Amount', type: 'decimal' }] }, { key: 'other', columns: [] }] });

/** A client over one version, backed by a connection definition or not. */
function client(backed: boolean) {
  const version = toolVersion({ toolVersionId: TOOL_V1, inputSchemaJson: SCHEMA, ...(backed ? { isDefinitionBacked: true, connectorDefinitionVersionId: 'dv-1', definitionOperationKey: 'open_invoices' } : {}) });
  return fakeToolClient({ getToolVersion: vi.fn().mockResolvedValue(version) });
}

/** The editor over a stateful node. */
function Host({ backed = true, read }: { backed?: boolean; read?: (id: string) => Promise<string> }) {
  const [node, setNode] = useState<GraphNode>({ nodeId: 'n1', nodeType: 'tool.run', properties: { ToolId: TOOL_ID, ToolVersionId: TOOL_V1 } });
  const [catalog] = useState(() => client(backed));
  return <ToolArgumentsEditor node={node} toolCatalog={catalog} readDefinitionManifest={read} onPropertyChange={(k, v) => setNode((n) => ({ ...n, properties: { ...n.properties, [k]: v } }))} />;
}

/** Types into one generated field. */
function type(name: string, value: string) {
  fireEvent.change(within(screen.getByTestId(`tool-arg-${name}`)).getByRole('textbox'), { target: { value } });
}

describe('Run tool step inputs for a query', () => {
  it('shows each input as @name with its type in words and required', async () => {
    render(<Host />);
    const vendor = await screen.findByTestId('tool-arg-vendorId');
    expect(vendor).toHaveTextContent('@vendorId');
    expect(vendor).toHaveTextContent('whole number');
    expect(vendor).toHaveTextContent('required');
    expect(screen.getByTestId('tool-arg-minAmount')).toHaveTextContent('number');
    expect(screen.getByTestId('tool-arg-onlyOpen')).toHaveTextContent('true or false');
    expect(screen.getByTestId('tool-arg-since')).toHaveTextContent('date');
    expect(screen.getByTestId('tool-arg-at')).toHaveTextContent('date and time');
    expect(screen.getByTestId('tool-arg-ref')).toHaveTextContent('ID');
    expect(screen.getByTestId('tool-arg-name')).toHaveTextContent('text');
    expect(screen.getByTestId('tool-arg-name')).not.toHaveTextContent('required');
  });

  it('warns inline when a literal does not fit the type, with the same rules as the server', async () => {
    render(<Host />);
    await screen.findByTestId('tool-arg-vendorId');
    for (const bad of ['abc', '1,042', '1e3', '+5', '0x10', '1234567890123456789']) {
      type('vendorId', bad);
      expect(screen.getByTestId('tool-arg-warning-vendorId')).toHaveTextContent('This is not a whole number.');
    }
    for (const good of ['1042', '-7', '123456789012345678']) {
      type('vendorId', good);
      expect(screen.queryByTestId('tool-arg-warning-vendorId')).toBeNull();
    }
    type('minAmount', '12.5');
    expect(screen.queryByTestId('tool-arg-warning-minAmount')).toBeNull();
    type('minAmount', '12.');
    expect(screen.getByTestId('tool-arg-warning-minAmount')).toHaveTextContent('This is not a number.');
  });

  it('does not warn for a binding, an empty value, or a text input', async () => {
    render(<Host />);
    await screen.findByTestId('tool-arg-vendorId');
    type('vendorId', '{{item.VendorId}}');
    expect(screen.queryByTestId('tool-arg-warning-vendorId')).toBeNull();
    type('vendorId', 'x');
    type('vendorId', '');
    expect(screen.queryByTestId('tool-arg-warning-vendorId')).toBeNull();
    type('name', 'anything at all');
    expect(screen.queryByTestId('tool-arg-warning-name')).toBeNull();
  });

  it('accepts true and false in any case for a true or false input', async () => {
    render(<Host />);
    await screen.findByTestId('tool-arg-onlyOpen');
    // A true or false input is a choice list, so its values are never free text; the lines text is where a literal can be typed.
    fireEvent.change(screen.getByLabelText('Arguments as lines'), { target: { value: 'onlyOpen = TRUE' } });
    expect(screen.queryByTestId('tool-arg-warning-onlyOpen')).toBeNull();
  });

  it('shows the declared columns under Output from the pinned definition version', async () => {
    const read = vi.fn().mockResolvedValue(MANIFEST);
    render(<Host read={read} />);
    await waitFor(() => expect(screen.getByTestId('tool-output-sample')).toHaveTextContent('sample (InvoiceId, Amount)'));
    expect(read).toHaveBeenCalledWith('dv-1');
    expect(screen.getByTestId('tool-output')).toHaveTextContent('Output');
  });

  it('shows just sample, and says so, when the columns are not available', async () => {
    render(<Host read={vi.fn().mockRejectedValue(new Error('no'))} />);
    await screen.findByTestId('tool-output');
    expect(screen.getByTestId('tool-output-sample')).toHaveTextContent(/^sample$/);
    expect(screen.getByTestId('tool-output')).toHaveTextContent('The columns of the sample are not available here.');
  });

  it('keeps the plain labels and no Output block for a tool that is not connection-backed', async () => {
    render(<Host backed={false} />);
    const vendor = await screen.findByTestId('tool-arg-vendorId');
    expect(vendor).not.toHaveTextContent('@vendorId');
    expect(vendor).toHaveTextContent('*');
    expect(screen.queryByTestId('tool-output')).toBeNull();
    expect(TOOL_ARGUMENTS_KEY).toBeTruthy();
  });
});
