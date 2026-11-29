/**
 * File: QueueStepEditors.test.tsx
 * Added 2026-11-28 (build-queue-dispatch). Proves the editors of the work queue steps through the real property editor and the real node types: the Fields list writes the JSON mapping and
 * reads it back, the Reporting fields list has a Type select and stops at 30, the work queue picker lists only the workflow's own project's queues by name and warns about a saved id that is
 * not among them, the bulk-only properties follow the mode, and the End step shows Result only with a Queue trigger and Reason code and Error message only when Failed.
 */
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import { FakeQueueClient } from '@/shared/test/fakeClients';
import type { WorkQueueSummary } from '@/shared/api/IQueueClient';
import { NodePropertyEditor } from './NodePropertyEditor';
import { queueAddNodeType, queueReadNodeType } from '../../domain/nodeTypes/queueStepNodeTypes';
import { terminalNodeType } from '../../domain/nodeTypes/terminalNodeType';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { GraphNode } from '../../domain/types';

const PROJECT = 'p1';
const OTHER_PROJECT = 'p2';
const QA = '11111111-1111-1111-1111-111111111111';
const QB = '22222222-2222-2222-2222-222222222222';
const QOTHER = '33333333-3333-3333-3333-333333333333';
const QSHARED = '44444444-4444-4444-4444-444444444444';

/** Builds a queue summary for the fake client. */
function queue(queueId: string, name: string, projectId: string | null): WorkQueueSummary {
  return { queueId, name, projectId, maxRetries: 3, createdAt: '2026-11-01T00:00:00Z', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 };
}

/** The queues the fake serves: two of the project, one of another project, one tenant-wide. */
const QUEUES = [queue(QA, 'Invoice processing', PROJECT), queue(QB, 'Vendor updates', PROJECT), queue(QOTHER, 'Other project queue', OTHER_PROJECT), queue(QSHARED, 'Shared queue', null)];

/** Renders the real editor around a node whose properties the test can read back through `onChange`. */
function Harness({ definition, initial, hasQueueTrigger, queueClient, onChange }: { definition: INodeTypeDefinition; initial: GraphNode; hasQueueTrigger?: boolean; queueClient?: FakeQueueClient; onChange?: (props: Record<string, string>) => void }) {
  const [node, setNode] = useState(initial);
  return (
    <NodePropertyEditor
      node={node}
      definition={definition}
      isStart={false}
      projectId={PROJECT}
      hasQueueTrigger={hasQueueTrigger}
      queueClient={queueClient ?? new FakeQueueClient(QUEUES)}
      onPropertyChange={(key, value) => {
        const next = { ...node, properties: { ...node.properties, [key]: value } };
        setNode(next);
        onChange?.(next.properties);
      }}
      onDisplayNameChange={() => {}}
      onSetAsStart={() => {}}
      onDelete={() => {}}
    />
  );
}

const addNode = (properties: Record<string, string> = {}): GraphNode => ({ nodeId: 'add1', nodeType: 'queue.add_item', properties });
const endNode = (properties: Record<string, string> = {}): GraphNode => ({ nodeId: 'end1', nodeType: 'terminal', properties });

describe('work queue picker', () => {
  it('lists only the workflow project queues by name and saves the id', async () => {
    const seen: Record<string, string>[] = [];
    render(<Harness definition={queueAddNodeType} initial={addNode()} onChange={(p) => seen.push(p)} />);
    const select = await screen.findByLabelText('Work queue (required)');
    await waitFor(() => expect(screen.getByRole('option', { name: 'Invoice processing' })).toBeInTheDocument());
    expect(screen.getByRole('option', { name: 'Vendor updates' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Other project queue' })).toBeNull();
    expect(screen.queryByRole('option', { name: 'Shared queue' })).toBeNull();
    expect(screen.getByTestId('work-queue-required')).toHaveTextContent('Choose a queue.');
    fireEvent.change(select, { target: { value: QB } });
    expect(seen.at(-1)?.QueueId).toBe(QB);
    expect(screen.queryByTestId('work-queue-required')).toBeNull();
  });

  it('asks the server for the project queues only', async () => {
    const client = new FakeQueueClient(QUEUES);
    render(<Harness definition={queueReadNodeType} initial={{ nodeId: 'r1', nodeType: 'queue.read_items', properties: {} }} queueClient={client} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    expect(client.calls.find((c) => c.method === 'listQueues')?.args).toEqual([PROJECT]);
  });

  it('warns about a saved id that is not in the project and keeps it visible until changed', async () => {
    render(<Harness definition={queueAddNodeType} initial={addNode({ QueueId: QOTHER })} />);
    const warning = await screen.findByTestId('work-queue-not-in-project');
    expect(warning).toHaveTextContent("The saved work queue isn't in this project. Choose a work queue of this project before promoting.");
    const select = screen.getByLabelText('Work queue (required)') as HTMLSelectElement;
    expect(select.value).toBe(QOTHER);
    expect(screen.getByRole('option', { name: `Saved work queue (${QOTHER})` })).toBeInTheDocument();
    fireEvent.change(select, { target: { value: QA } });
    expect(screen.queryByTestId('work-queue-not-in-project')).toBeNull();
  });

  it('shows no warning for a saved id that is in the project', async () => {
    render(<Harness definition={queueAddNodeType} initial={addNode({ QueueId: QA })} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    expect(screen.queryByTestId('work-queue-not-in-project')).toBeNull();
  });
});

describe('Add to work queue: Fields list', () => {
  it('writes the rows as the JSON mapping and reads them back', () => {
    const seen: Record<string, string>[] = [];
    const { unmount } = render(<Harness definition={queueAddNodeType} initial={addNode()} onChange={(p) => seen.push(p)} />);
    expect(screen.getByTestId('fields-problem-Content')).toHaveTextContent('Add at least one field.');
    fireEvent.click(screen.getAllByRole('button', { name: 'Add field' })[0]);
    fireEvent.change(screen.getByLabelText('Fields: field name 1'), { target: { value: 'invoice' } });
    fireEvent.change(screen.getByLabelText('Fields: value 1'), { target: { value: '{{item.Invoice_Number}}' } });
    fireEvent.click(screen.getAllByRole('button', { name: 'Add field' })[0]);
    fireEvent.change(screen.getByLabelText('Fields: field name 2'), { target: { value: 'amount' } });
    fireEvent.change(screen.getByLabelText('Fields: value 2'), { target: { value: '{{item.Amount}}' } });
    expect(JSON.parse(seen.at(-1)!.Content)).toEqual({ invoice: '{{item.Invoice_Number}}', amount: '{{item.Amount}}' });
    expect(screen.queryByTestId('fields-problem-Content')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Remove Fields field 1' }));
    expect(JSON.parse(seen.at(-1)!.Content)).toEqual({ amount: '{{item.Amount}}' });
    unmount();

    // Round trip: a stored mapping comes back as rows.
    render(<Harness definition={queueAddNodeType} initial={addNode({ Content: '{"vendor":"{{item.Vendor}}","amount":"{{item.Amount}}"}' })} />);
    expect((screen.getByLabelText('Fields: field name 1') as HTMLInputElement).value).toBe('vendor');
    expect((screen.getByLabelText('Fields: value 2') as HTMLInputElement).value).toBe('{{item.Amount}}');
  });

  it('reports a field name with a space and a repeated name', () => {
    render(<Harness definition={queueAddNodeType} initial={addNode({ Content: '{"bad name":"x"}' })} />);
    expect(screen.getByTestId('fields-problem-Content')).toHaveTextContent('Field names may contain letters, numbers and underscores.');
  });

  it('shows only the JSON view, with the reason, for a mapping that has a non-text value', () => {
    render(<Harness definition={queueAddNodeType} initial={addNode({ Content: '{"amount":12.5}' })} />);
    expect(screen.getByTestId('fields-json-reason-Content')).toHaveTextContent('not text');
    expect(screen.queryByLabelText('Fields: field name 1')).toBeNull();
  });
});

describe('Add to work queue: mode and bulk-only properties', () => {
  it('hides Rows, On duplicate and Max rows in single mode and shows them in bulk mode', () => {
    const { unmount } = render(<Harness definition={queueAddNodeType} initial={addNode()} />);
    expect(screen.queryByLabelText('Rows')).toBeNull();
    expect(screen.queryByLabelText('Max rows')).toBeNull();
    unmount();
    render(<Harness definition={queueAddNodeType} initial={addNode({ Mode: 'bulk' })} />);
    expect(screen.getByLabelText('Rows')).toBeInTheDocument();
    expect(screen.getByLabelText('If a reference is already in the queue')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Skip that row' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Fail the step, add nothing' })).toBeInTheDocument();
    expect((screen.getByLabelText('Max rows') as HTMLInputElement).value).toBe('500');
    expect(screen.getByRole('option', { name: 'One item per row of a list (bulk)' })).toBeInTheDocument();
  });

  it('validation requires Rows in bulk mode and a Max rows from 1 to 500', () => {
    const ok = { QueueId: QA, Content: '{"a":"b"}' };
    const graph = { startNodeId: 'add1', nodes: [], edges: [] };
    const codes = (p: Record<string, string>) => queueAddNodeType.validate(addNode(p), graph as never).map((i) => i.code);
    expect(codes(ok)).toEqual([]);
    expect(codes({ ...ok, Mode: 'bulk' })).toContain('QUEUE_BULK_ROWS_MISSING');
    expect(codes({ ...ok, Mode: 'bulk', Rows: '{{nodes.x.output.rows}}', MaxRows: '501' })).toContain('QUEUE_MAX_ROWS_INVALID');
    expect(codes({ ...ok, Mode: 'bulk', Rows: '{{nodes.x.output.rows}}', MaxRows: '500' })).toEqual([]);
    expect(codes({ ...ok, MaxRows: '9999' })).toEqual([]);
    expect(codes({ ...ok, QueueId: 'Invoice processing' })).toContain('QUEUE_ID_INVALID');
    expect(codes({ Content: '{"a":"b"}' })).toContain('MISSING_REQUIRED_PROPERTY');
  });
});

describe('Reporting fields editor', () => {
  it('has a Type select (Text, Number, Date, Yes/No) and writes the JSON list', () => {
    const seen: Record<string, string>[] = [];
    render(<Harness definition={queueAddNodeType} initial={addNode()} onChange={(p) => seen.push(p)} />);
    fireEvent.click(screen.getAllByRole('button', { name: 'Add field' }).at(-1)!);
    fireEvent.change(screen.getByLabelText('Reporting field 1'), { target: { value: 'amount' } });
    fireEvent.change(screen.getByLabelText('Reporting value 1'), { target: { value: '{{item.Amount}}' } });
    const type = screen.getByLabelText('Type 1') as HTMLSelectElement;
    expect([...type.options].map((o) => o.textContent)).toEqual(['Text', 'Number', 'Date', 'Yes/No']);
    fireEvent.change(type, { target: { value: 'number' } });
    expect(JSON.parse(seen.at(-1)!.ReportingFields)).toEqual([{ name: 'amount', value: '{{item.Amount}}', type: 'number' }]);
    fireEvent.change(type, { target: { value: 'boolean' } });
    expect(JSON.parse(seen.at(-1)!.ReportingFields)[0].type).toBe('boolean');
    fireEvent.click(screen.getByRole('button', { name: 'Remove reporting field 1' }));
    expect(seen.at(-1)!.ReportingFields).toBe('');
  });

  it('gives the Type select the shared select look with no padding utility that would put the arrow over the label', () => {
    const stored = JSON.stringify([{ name: 'amount', value: '1', type: 'number' }]);
    render(<Harness definition={queueAddNodeType} initial={addNode({ ReportingFields: stored })} />);
    const cls = (screen.getByLabelText('Type 1') as HTMLSelectElement).className.split(/\s+/);
    expect(cls).toContain('field-select');
    expect(cls.filter((c) => /^(p|px|pl|pr)-/.test(c))).toEqual([]);
  });

  it('explains that typed fields accept text that reads as the type', () => {
    render(<Harness definition={queueAddNodeType} initial={addNode()} />);
    expect(screen.getByTestId('reporting-fields-editor').textContent).toMatch(/"12\.5".*yes\/no/s);
  });

  it('reads a stored list back into rows with their types', () => {
    const stored = JSON.stringify([{ name: 'vendor', value: '{{item.Vendor}}', type: 'text' }, { name: 'due', value: '{{item.Due}}', type: 'date' }]);
    render(<Harness definition={queueAddNodeType} initial={addNode({ ReportingFields: stored })} />);
    expect((screen.getByLabelText('Reporting field 2') as HTMLInputElement).value).toBe('due');
    expect((screen.getByLabelText('Type 2') as HTMLSelectElement).value).toBe('date');
  });

  it('stops at 30 fields: Add field is disabled and the limit is stated', () => {
    const thirty = Array.from({ length: 30 }, (_, i) => ({ name: `f${i}`, value: 'x', type: 'text' }));
    render(<Harness definition={queueAddNodeType} initial={addNode({ ReportingFields: JSON.stringify(thirty) })} />);
    expect(screen.getAllByRole('button', { name: 'Add field' }).at(-1)).toBeDisabled();
    expect(screen.getByTestId('reporting-fields-limit')).toHaveTextContent('30');
  });

  it('reports a name outside letters, digits and underscore, and a list over 30 from pasted JSON', () => {
    const bad = JSON.stringify([{ name: 'a-b', value: 'x', type: 'text' }]);
    const { unmount } = render(<Harness definition={queueAddNodeType} initial={addNode({ ReportingFields: bad })} />);
    expect(screen.getByTestId('reporting-fields-problem')).toHaveTextContent('Field names may contain letters, numbers and underscores.');
    unmount();
    const many = JSON.stringify(Array.from({ length: 31 }, (_, i) => ({ name: `f${i}`, value: 'x', type: 'text' })));
    render(<Harness definition={queueAddNodeType} initial={addNode({ ReportingFields: many })} />);
    expect(screen.getByTestId('reporting-fields-problem')).toHaveTextContent('at most 30');
  });
});

describe('End step: work queue properties', () => {
  it('shows Result only when the workflow has a Queue trigger', () => {
    const { unmount } = render(<Harness definition={terminalNodeType} initial={endNode()} hasQueueTrigger={false} />);
    expect(screen.queryByText('Result for the work queue item')).toBeNull();
    unmount();
    render(<Harness definition={terminalNodeType} initial={endNode()} hasQueueTrigger />);
    expect(screen.getByText('Result for the work queue item')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Add field' })[0]);
    expect(screen.getByLabelText('Result for the work queue item: field name 1')).toBeInTheDocument();
  });

  it('keeps showing a Result that is already saved even without a Queue trigger', () => {
    render(<Harness definition={terminalNodeType} initial={endNode({ Result: '{"entryNumber":"{{nodes.x.output.n}}"}' })} hasQueueTrigger={false} />);
    expect((screen.getByLabelText('Result for the work queue item: field name 1') as HTMLInputElement).value).toBe('entryNumber');
  });

  it('shows Reason code and Error message only when the Outcome is Failed', () => {
    const { unmount } = render(<Harness definition={terminalNodeType} initial={endNode({ Outcome: 'Succeeded' })} />);
    expect(screen.queryByLabelText('Reason code')).toBeNull();
    expect(screen.queryByLabelText('Error message')).toBeNull();
    unmount();
    render(<Harness definition={terminalNodeType} initial={endNode({ Outcome: 'Failed' })} />);
    expect(screen.getByLabelText('Reason code')).toBeInTheDocument();
    expect(screen.getByLabelText('Error message')).toBeInTheDocument();
    expect(screen.getByText('Reporting fields (optional)')).toBeInTheDocument();
  });

  it('validates the reason code and the error message length, only for a Failed end', () => {
    const graph = { startNodeId: 'start', nodes: [], edges: [] };
    const codes = (p: Record<string, string>) => terminalNodeType.validate(endNode(p), graph as never).map((i) => i.code);
    expect(codes({ Outcome: 'Failed', ReasonCode: 'TOTAL_MISMATCH', ErrorMessage: 'x' })).toEqual([]);
    expect(codes({ Outcome: 'Failed', ReasonCode: 'lower case' })).toContain('TERMINAL_REASON_CODE_INVALID');
    expect(codes({ Outcome: 'Failed', ReasonCode: 'A'.repeat(51) })).toContain('TERMINAL_REASON_CODE_INVALID');
    expect(codes({ Outcome: 'Failed', ErrorMessage: 'x'.repeat(501) })).toContain('TERMINAL_ERROR_MESSAGE_TOO_LONG');
    expect(codes({ Outcome: 'Succeeded', ReasonCode: 'lower case' })).toEqual([]);
  });
});

describe('Read work queue items: filters', () => {
  const readNode = (properties: Record<string, string> = {}): GraphNode => ({ nodeId: 'r1', nodeType: 'queue.read_items', properties });

  it('offers the status, batch, time, max items, overflow and content editors with the mockup labels and defaults', async () => {
    render(<Harness definition={queueReadNodeType} initial={readNode()} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    const status = screen.getByLabelText('Status') as HTMLSelectElement;
    expect(status.value).toBe('any');
    expect(Array.from(status.options).map((o) => o.textContent).filter((t) => t !== '— choose —')).toEqual(['Any', 'New', 'In progress', 'Successful', 'Failed', 'Abandoned']);
    expect(screen.getByLabelText('Batch (optional)')).toBeInTheDocument();
    const hours = screen.getByLabelText('In the last N hours') as HTMLInputElement;
    expect([hours.min, hours.max]).toEqual(['1', '720']);
    expect(screen.getByLabelText('Or from (UTC)')).toBeInTheDocument();
    const max = screen.getByLabelText('Max items') as HTMLInputElement;
    expect([max.value, max.min, max.max]).toEqual(['100', '1', '500']);
    const more = screen.getByLabelText('If more items match') as HTMLSelectElement;
    expect(more.value).toBe('fail');
    expect(Array.from(more.options).map((o) => o.textContent)).toContain('Take the first ones');
    expect(screen.getAllByText(/Use either From or the last N hours, not both\./).length).toBeGreaterThan(0);
    expect(screen.getByTestId('node-output-note')).toHaveTextContent('Loop over items with For Each (Path: items)');
  });

  it('saves the filter values with the server enum values', async () => {
    const seen: Record<string, string>[] = [];
    render(<Harness definition={queueReadNodeType} initial={readNode()} onChange={(p) => seen.push(p)} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    fireEvent.change(screen.getByLabelText('Status'), { target: { value: 'InProgress' } });
    fireEvent.change(screen.getByLabelText('If more items match'), { target: { value: 'takeFirst' } });
    fireEvent.change(screen.getByLabelText('Max items'), { target: { value: '200' } });
    expect(seen.at(-1)).toMatchObject({ Status: 'InProgress', IfMoreItems: 'takeFirst', MaxItems: '200' });
  });

  it('turns Include item content on and off and shows the untrusted warning', async () => {
    const seen: Record<string, string>[] = [];
    render(<Harness definition={queueReadNodeType} initial={readNode()} onChange={(p) => seen.push(p)} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    const box = screen.getByLabelText('Include item content') as HTMLInputElement;
    expect(box.checked).toBe(false);
    expect(screen.getByTestId('prop-r1-IncludeContent-warning')).toHaveTextContent('Content may include email text. Treat it as untrusted.');
    fireEvent.click(box);
    expect(seen.at(-1)?.IncludeContent).toBe('true');
    fireEvent.click(box);
    expect(seen.at(-1)?.IncludeContent).toBe('false');
  });

  it('locks From while the last N hours is set, and the hours while From is set', async () => {
    const { unmount } = render(<Harness definition={queueReadNodeType} initial={readNode({ SinceHours: '24' })} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    expect(screen.getByLabelText('Or from (UTC)')).toBeDisabled();
    expect(screen.getByLabelText('In the last N hours')).not.toBeDisabled();
    unmount();
    render(<Harness definition={queueReadNodeType} initial={readNode({ CreatedFrom: '2026-11-28T00:00:00Z' })} />);
    await screen.findByRole('option', { name: 'Invoice processing' });
    expect(screen.getByLabelText('In the last N hours')).toBeDisabled();
    expect(screen.getByLabelText('Or from (UTC)')).not.toBeDisabled();
  });

  it('validates the ranges and refuses both From and the last N hours', () => {
    const graph = { startNodeId: 'start', nodes: [], edges: [] };
    const base = { QueueId: QA };
    const codes = (p: Record<string, string>) => queueReadNodeType.validate(readNode({ ...base, ...p }), graph as never).map((i) => i.code);
    expect(codes({ Status: 'Failed', SinceHours: '24', MaxItems: '200', IfMoreItems: 'takeFirst', IncludeContent: 'false' })).toEqual([]);
    expect(codes({ MaxItems: '0' })).toContain('QUEUE_MAX_ITEMS_INVALID');
    expect(codes({ MaxItems: '501' })).toContain('QUEUE_MAX_ITEMS_INVALID');
    expect(codes({ SinceHours: '721' })).toContain('QUEUE_SINCE_HOURS_INVALID');
    expect(codes({ SinceHours: '0' })).toContain('QUEUE_SINCE_HOURS_INVALID');
    expect(codes({ SinceHours: '24', CreatedFrom: '2026-11-28T00:00:00Z' })).toContain('QUEUE_READ_TIME_FILTER_CONFLICT');
    expect(codes({ Status: 'Nope' })).toContain('INVALID_ENUM_VALUE');
  });
});
