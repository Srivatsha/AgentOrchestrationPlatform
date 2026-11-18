// File: toolRunNodeType.test.ts
// Proves the "tool.run" node type definition (build-run-tool-step): its schema shape (the pin is config and never bindable,
// Arguments is the one bindable input, MaxRecords is optional config), its place in the registry and palette group, and its
// validation codes, which match the server's: MISSING_REQUIRED_PROPERTY, TOOL_PIN_INVALID (a binding or "latest"),
// MAX_RECORDS_INVALID (1 to 1,000), TOOL_ARGUMENTS_INVALID (lines that do not parse, more than 50), RETRY_POLICY_INVALID.

import { describe, expect, it } from 'vitest';
import type { GraphNode, WorkflowGraph } from '../types';
import { buildNodeTypeRegistry } from './registry';
import { toolRunNodeType, TOOL_RUN_TYPE_ID } from './toolRunNodeType';

const TOOL = '33333333-3333-3333-3333-333333333333';
const VERSION = '44444444-4444-4444-4444-444444444441';
const GRAPH: WorkflowGraph = { startNodeId: 'n1', nodes: [], edges: [] };

/** A tool.run node with the given properties over a valid pin. */
function node(properties: Record<string, string> = {}): GraphNode {
  return { nodeId: 'n1', nodeType: TOOL_RUN_TYPE_ID, properties: { ToolId: TOOL, ToolVersionId: VERSION, ...properties } };
}

/** The codes validate() reports for a node. */
function codes(n: GraphNode): string[] {
  return toolRunNodeType.validate(n, GRAPH).map((i) => i.code);
}

describe('tool.run node type', () => {
  it('is an action in the Actions palette group, registered after agent.invoke', () => {
    const keys = [...buildNodeTypeRegistry(['HttpApi']).keys()];
    expect(keys.indexOf('tool.run')).toBe(keys.indexOf('agent.invoke') + 1);
    expect(toolRunNodeType.category).toBe('action');
    expect(toolRunNodeType.paletteGroup).toBe('Actions');
    expect(toolRunNodeType.displayName).toBe('Run tool');
  });

  it('pins by literal id (never bindable) and binds only Arguments', () => {
    const s = toolRunNodeType.getPropertySchema();
    expect(s.ToolId).toMatchObject({ required: true, role: 'config', picker: 'tool' });
    expect(s.ToolVersionId).toMatchObject({ required: true, role: 'config', picker: 'toolVersion' });
    expect(s.Arguments).toMatchObject({ role: 'input', bindable: true, picker: 'toolArguments' });
    expect(s.MaxRecords).toMatchObject({ type: 'number', role: 'config' });
    expect(Object.entries(s).filter(([, f]) => f.bindable).map(([k]) => k)).toEqual(['Arguments']);
  });

  it('describes the result envelope as its output', () => {
    expect(Object.keys(toolRunNodeType.getOutputSchema!())).toEqual(['summary', 'sample', 'artifactRef', 'truncated', 'rowCount']);
  });

  it('accepts a valid pin with arguments, a cap and retry settings', () => {
    expect(codes(node({ Arguments: 'status = open\npage = {{input.page}}', MaxRecords: '200', MaxAttempts: '3' }))).toEqual([]);
  });

  it('requires both ids', () => {
    expect(codes({ nodeId: 'n1', nodeType: TOOL_RUN_TYPE_ID, properties: {} })).toEqual(['MISSING_REQUIRED_PROPERTY', 'MISSING_REQUIRED_PROPERTY']);
  });

  it('refuses a binding or "latest" as the pin', () => {
    expect(codes(node({ ToolVersionId: '{{input.version}}' }))).toEqual(['TOOL_PIN_INVALID']);
    expect(codes(node({ ToolVersionId: 'latest' }))).toEqual(['TOOL_PIN_INVALID']);
    expect(codes(node({ ToolId: 'latest' }))).toEqual(['TOOL_PIN_INVALID']);
  });

  it.each(['0', '1001', '2.5', '-3', 'many', '1e3'])('refuses Max records %s', (value) => {
    expect(codes(node({ MaxRecords: value }))).toEqual(['MAX_RECORDS_INVALID']);
  });

  it.each(['1', '1000', ' 50 '])('accepts Max records %s', (value) => {
    expect(codes(node({ MaxRecords: value }))).toEqual([]);
  });

  it('refuses arguments that do not parse, repeat a name or exceed 50 lines', () => {
    expect(codes(node({ Arguments: 'not a line' }))).toEqual(['TOOL_ARGUMENTS_INVALID']);
    expect(codes(node({ Arguments: 'a = 1\na = 2' }))).toEqual(['TOOL_ARGUMENTS_INVALID']);
    const many = Array.from({ length: 51 }, (_, i) => `a${i} = ${i}`).join('\n');
    expect(codes(node({ Arguments: many }))).toEqual(['TOOL_ARGUMENTS_INVALID']);
  });

  it('checks the retry policy', () => {
    expect(codes(node({ MaxAttempts: '99' }))).toEqual(['RETRY_POLICY_INVALID']);
  });
});
