// File: dataTransformNodeType.test.ts
// Tests for the Map Data node type (data.transform, build-agent-contracts): its identity in the palette (name, category, group),
// its property schema (Mapping bindable JSON input, OutputSchemaJson not bindable), output fields from the Mapping keys, and
// validation (required Mapping, JSON shape and limits, output schema must be a JSON object). The parity with the server
// descriptor is proven by nodeTypeParity.test.ts.

import { describe, expect, it } from 'vitest';
import type { GraphNode } from '../types';
import { DATA_TRANSFORM_TYPE_ID, dataTransformNodeType } from './dataTransformNodeType';
import { buildNodeTypeRegistry } from './registry';

const graph = { startNodeId: 'm', nodes: [], edges: [] };
const node = (properties: Record<string, string>): GraphNode => ({ nodeId: 'm', nodeType: DATA_TRANSFORM_TYPE_ID, properties });
const codes = (properties: Record<string, string>) => dataTransformNodeType.validate(node(properties), graph).map((i) => i.code);

describe('data.transform (Map Data)', () => {
  it('is registered as an action node named Map Data in the Flow control palette group, with no retry keys', () => {
    const def = buildNodeTypeRegistry(['HttpApi']).get(DATA_TRANSFORM_TYPE_ID)!;
    expect(def.displayName).toBe('Map Data');
    expect(def.category).toBe('action');
    expect(def.paletteGroup).toBe('Flow control');
    expect(Object.keys(def.getPropertySchema()).sort()).toEqual(['Mapping', 'OutputSchemaJson']);
  });

  it('has a bindable input Mapping and a non-bindable config OutputSchemaJson, both JSON-formatted', () => {
    const schema = dataTransformNodeType.getPropertySchema();
    expect(schema['Mapping']).toMatchObject({ role: 'input', bindable: true, required: true, format: 'json' });
    expect(schema['OutputSchemaJson']).toMatchObject({ role: 'config', format: 'jsonSchema' });
    expect(schema['OutputSchemaJson'].bindable).toBeFalsy();
    expect(schema['OutputSchemaJson'].required).toBeFalsy();
  });

  it('documents the Mapping keys as its output fields', () => {
    const out = dataTransformNodeType.getOutputSchema!(node({ Mapping: '{"subject":{"a":1},"rules":["x"]}' }));
    expect(Object.keys(out)).toEqual(['subject', 'rules']);
    expect(out['subject'].type).toBe('object');
    expect(out['rules'].type).toBe('array');
    expect(dataTransformNodeType.getOutputSchema!(node({}))).toEqual({});
  });

  it('requires a Mapping', () => {
    expect(codes({})).toContain('MISSING_REQUIRED_PROPERTY');
    expect(codes({ Mapping: '  ' })).toContain('MISSING_REQUIRED_PROPERTY');
  });

  it('accepts a well-formed Mapping with bindings, optional leaves and nesting', () => {
    expect(codes({ Mapping: '{"subject":{"total":"{{nodes.x.output.result.total}}","po":{"$optional":"{{nodes.x.output.result.po}}"}},"rules":["a","b"]}' })).toEqual([]);
  });

  it('blocks a Mapping that is not a JSON object, and one that is too large in values or depth', () => {
    expect(codes({ Mapping: '{oops' })).toEqual(['TRANSFORM_MAPPING_INVALID']);
    expect(codes({ Mapping: '[1,2]' })).toEqual(['TRANSFORM_MAPPING_INVALID']);
    const many = JSON.stringify(Object.fromEntries(Array.from({ length: 310 }, (_, i) => [`k${i}`, i])));
    expect(codes({ Mapping: many })).toEqual(['TRANSFORM_MAPPING_INVALID']);
    let deep: unknown = 1;
    for (let i = 0; i < 10; i++) deep = { n: deep };
    expect(codes({ Mapping: JSON.stringify(deep) })).toEqual(['TRANSFORM_MAPPING_INVALID']);
  });

  it('blocks an output schema that is not a JSON object, and accepts a blank or object one', () => {
    expect(codes({ Mapping: '{}', OutputSchemaJson: '[1]' })).toEqual(['TRANSFORM_OUTPUT_SCHEMA_INVALID']);
    expect(codes({ Mapping: '{}', OutputSchemaJson: '{bad' })).toEqual(['TRANSFORM_OUTPUT_SCHEMA_INVALID']);
    expect(codes({ Mapping: '{}', OutputSchemaJson: '' })).toEqual([]);
    expect(codes({ Mapping: '{}', OutputSchemaJson: '{"type":"object"}' })).toEqual([]);
  });
});
