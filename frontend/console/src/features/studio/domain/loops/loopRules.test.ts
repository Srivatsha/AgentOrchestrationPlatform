// File: loopRules.test.ts
// Proves the Max items default (from a Read table's Max rows, capped at 500, never over an author's value), the three
// promotion warnings, the loop wording, the binding scope's item fields, and that the validator reports the warnings
// without blocking.

import { describe, expect, it } from 'vitest';
import { computeAvailableBindings, itemFieldsFor } from '../dataMapping/bindingScope';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import { GraphValidator } from '../validation/GraphValidator';
import { effectiveMaxItems, itemsAvailableFrom, maxItemsDefaultFor, previousStepOf } from './forEachDefaults';
import { edge, emptyLoopGraph, node, rowsLoopGraph } from './loopFixtures';
import { loopFrameWarnings } from './loopWarnings';
import { loopWordsFor } from './loopWording';

describe('Max items default', () => {
  it('uses a Read table\'s Max rows when set, capped at 500', () => {
    expect(itemsAvailableFrom(node('r', 'file.read_table', { MaxRows: '120' }))).toBe(120);
    expect(itemsAvailableFrom(node('r', 'file.read_table', { MaxRows: '9000' }))).toBe(500);
    expect(itemsAvailableFrom(node('r', 'file.read_table', {}))).toBe(500);
  });

  it('knows nothing for other steps or an unreadable value', () => {
    expect(itemsAvailableFrom(node('r', 'tool.run'))).toBeNull();
    expect(itemsAvailableFrom(node('r', 'file.read_table', { MaxRows: 'lots' }))).toBeNull();
    expect(itemsAvailableFrom(null)).toBeNull();
  });

  it('proposes the Read table limit for a fresh For Each', () => {
    expect(maxItemsDefaultFor(rowsLoopGraph({ readProps: { MaxRows: '200' } }), 'loop')).toEqual({ MaxItems: '200' });
    expect(maxItemsDefaultFor(rowsLoopGraph(), 'loop')).toEqual({ MaxItems: '500' });
  });

  it('never overwrites a value the author set', () => {
    expect(maxItemsDefaultFor(rowsLoopGraph({ readProps: { MaxRows: '200' }, loopProps: { MaxItems: '75' } }), 'loop')).toBeNull();
  });

  it('treats the untouched platform default of 50 as unset', () => {
    expect(maxItemsDefaultFor(rowsLoopGraph({ readProps: { MaxRows: '200' }, loopProps: { MaxItems: '50' } }), 'loop')).toEqual({ MaxItems: '200' });
  });

  it('keeps 50 when the previous step says nothing, and when the source is the run input', () => {
    const graph = rowsLoopGraph();
    const other = { ...graph, nodes: graph.nodes.map((n) => (n.nodeId === 'read' ? { ...n, nodeType: 'tool.run' } : n)) };
    expect(maxItemsDefaultFor(other, 'loop')).toBeNull();
    expect(maxItemsDefaultFor(rowsLoopGraph({ loopProps: { Source: 'input' } }), 'loop')).toBeNull();
  });

  it('finds the single feeding step, ignoring the loop-back, and none when two steps feed the loop', () => {
    expect(previousStepOf(rowsLoopGraph(), 'loop')?.nodeId).toBe('read');
    const graph = rowsLoopGraph();
    expect(previousStepOf({ ...graph, nodes: [...graph.nodes, node('other')], edges: [...graph.edges, edge('other', 'loop')] }, 'loop')).toBeNull();
  });

  it('reads the effective Max items, 50 when unset or invalid', () => {
    expect(effectiveMaxItems(node('l', 'loop.foreach', { MaxItems: '80' }))).toBe(80);
    expect(effectiveMaxItems(node('l', 'loop.foreach', { MaxItems: 'x' }))).toBe(50);
    expect(effectiveMaxItems(node('l', 'loop.foreach'))).toBe(50);
  });
});

describe('loop frame warnings', () => {
  it('warns about an empty frame', () => {
    const issues = loopFrameWarnings(emptyLoopGraph());
    const empty = issues.find((i) => i.code === 'LOOP_FRAME_EMPTY')!;
    expect(empty.severity).toBe('warning');
    expect(empty.nodeId).toBe('loop');
    expect(empty.message).toMatch(/no steps inside/);
  });

  it('warns about a body step that leads out of the loop, naming the step', () => {
    const graph = rowsLoopGraph({ loopProps: { MaxItems: '500' } });
    const issues = loopFrameWarnings({ ...graph, edges: [...graph.edges, edge('a', 'end', 'OnFailure', 'e-a-end-fail')] });
    const leaves = issues.find((i) => i.code === 'LOOP_STEP_LEAVES_LOOP')!;
    expect(leaves.severity).toBe('warning');
    expect(leaves.nodeId).toBe('a');
    expect(leaves.edgeId).toBe('e-a-end-fail');
    expect(leaves.message).toMatch(/Check/);
  });

  it('warns when Max items is lower than what the Read table can return, and says what to do', () => {
    const issues = loopFrameWarnings(rowsLoopGraph({ readProps: { MaxRows: '300' }, loopProps: { MaxItems: '100' } }));
    const low = issues.find((i) => i.code === 'LOOP_MAX_ITEMS_TOO_LOW')!;
    expect(low.severity).toBe('warning');
    expect(low.nodeId).toBe('loop');
    expect(low.message).toMatch(/100/);
    expect(low.message).toMatch(/300/);
  });

  it('counts an unset Max items as 50 for that warning', () => {
    expect(loopFrameWarnings(rowsLoopGraph({ readProps: { MaxRows: '300' } })).some((i) => i.code === 'LOOP_MAX_ITEMS_TOO_LOW')).toBe(true);
  });

  it('says nothing about a healthy loop', () => {
    expect(loopFrameWarnings(rowsLoopGraph({ readProps: { MaxRows: '200' }, loopProps: { MaxItems: '200' } }))).toEqual([]);
  });

  it('shows up in the validator as a warning, never a blocking issue', () => {
    const validator = new GraphValidator(buildNodeTypeRegistry([]));
    const issues = validator.validate(rowsLoopGraph({ readProps: { MaxRows: '300', ArtifactId: '{{input.attachments[0].artifactId}}' }, loopProps: { MaxItems: '100' } }));
    const low = issues.find((i) => i.code === 'LOOP_MAX_ITEMS_TOO_LOW');
    expect(low?.severity).toBe('warning');
  });
});

describe('loop wording', () => {
  it('says rows after a Read table and names the source and cap', () => {
    const words = loopWordsFor(rowsLoopGraph({ loopProps: { MaxItems: '500' } }), 'loop');
    expect(words).toMatchObject({ each: 'each row', next: 'next row', after: 'after all rows', title: 'For each row', chip: '{{item}}' });
    expect(words.subtitle).toBe('rows from Read attachment, up to 500, one at a time');
  });

  it('falls back to items for any other source', () => {
    const graph = rowsLoopGraph();
    const other = { ...graph, nodes: graph.nodes.map((n) => (n.nodeId === 'read' ? { ...n, nodeType: 'tool.run' } : n)) };
    const words = loopWordsFor(other, 'loop');
    expect(words).toMatchObject({ each: 'each item', next: 'next item', after: 'after all items' });
    expect(words.subtitle).toBe('items from Read attachment, up to 50, one at a time');
  });

  it('names the run input when that is the source', () => {
    expect(loopWordsFor(rowsLoopGraph({ loopProps: { Source: 'input' } }), 'loop').subtitle).toBe('items from the run input, up to 50, one at a time');
  });
});

describe('binding scope inside a frame', () => {
  const registry = buildNodeTypeRegistry([]);

  it('offers the item and the columns of the Read table when its columns are named', () => {
    const graph = rowsLoopGraph({ readProps: { Columns: 'Amount\nVendor' } });
    expect(itemFieldsFor(graph, 'a')).toEqual(['Amount', 'Vendor']);
    const bindings = computeAvailableBindings(graph, 'a', registry);
    expect(bindings.inLoop).toBe(true);
    expect(bindings.itemFields).toEqual(['Amount', 'Vendor']);
  });

  it('takes the column names from the column types when no list of columns is kept', () => {
    expect(itemFieldsFor(rowsLoopGraph({ readProps: { ColumnTypes: 'Amount = number\nDue = date' } }), 'b')).toEqual(['Amount', 'Due']);
  });

  it('degrades to the plain item when the columns are unknown or the step is outside the loop', () => {
    expect(itemFieldsFor(rowsLoopGraph(), 'a')).toEqual([]);
    expect(itemFieldsFor(rowsLoopGraph({ readProps: { Columns: 'Amount' } }), 'end')).toEqual([]);
    expect(computeAvailableBindings(rowsLoopGraph(), 'a', registry).inLoop).toBe(true);
  });
});
