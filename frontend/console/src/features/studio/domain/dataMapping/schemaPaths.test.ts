// File: schemaPaths.test.ts
// Unit tests for the schema-to-paths helpers behind typed bindings (build-agent-contracts): parsing, the type at a path,
// the pickable path list (nested objects, arrays of objects, enums), the supported keyword subset (local $ref/$defs, allOf,
// anyOf/oneOf shallowly), a self-referencing schema, and the integer/number compatibility rule.

import { describe, expect, it } from 'vitest';
import { listSchemaPaths, MAX_SCHEMA_PATHS, parseSchemaText, typeAtPath, typeOf, typesCompatible, type SchemaNode } from './schemaPaths';

const INVOICE: SchemaNode = {
  type: 'object',
  required: ['vendor', 'total', 'lines'],
  properties: {
    vendor: { type: 'string' },
    total: { type: 'number' },
    currency: { type: 'string', enum: ['USD', 'EUR'] },
    address: { type: 'object', required: ['city'], properties: { city: { type: 'string' }, zip: { type: 'string' } } },
    lines: { type: 'array', items: { type: 'object', required: ['amount'], properties: { amount: { type: 'number' }, sku: { type: 'string' } } } },
    tags: { type: 'array', items: { type: 'string' } },
  },
};

describe('parseSchemaText', () => {
  it('treats blank text as no schema, an object as a schema, and anything else as an error', () => {
    expect(parseSchemaText('')).toEqual({ ok: true, schema: null });
    expect(parseSchemaText(null)).toEqual({ ok: true, schema: null });
    expect(parseSchemaText('{"type":"object"}')).toEqual({ ok: true, schema: { type: 'object' } });
    expect(parseSchemaText('[1]')).toMatchObject({ ok: false });
    expect(parseSchemaText('{oops')).toMatchObject({ ok: false });
  });
});

describe('listSchemaPaths', () => {
  it('lists nested object fields and array items in lines[0].amount style, with types and required flags', () => {
    const paths = listSchemaPaths(INVOICE);
    const byPath = new Map(paths.map((p) => [p.path, p]));
    expect(byPath.get('vendor')).toMatchObject({ type: 'string', required: true });
    expect(byPath.get('total')).toMatchObject({ type: 'number', required: true });
    expect(byPath.get('currency')).toMatchObject({ type: 'string', required: false, enumValues: ['USD', 'EUR'] });
    expect(byPath.get('address')).toMatchObject({ type: 'object' });
    expect(byPath.get('address.city')).toMatchObject({ type: 'string', required: false });
    expect(byPath.get('lines')).toMatchObject({ type: 'array', required: true });
    expect(byPath.get('lines[0].amount')).toMatchObject({ type: 'number' });
    expect(byPath.get('lines[0].sku')).toMatchObject({ type: 'string' });
    expect(byPath.get('tags[0]')).toMatchObject({ type: 'string' });
  });

  it('puts a prefix in front of every path', () => {
    expect(listSchemaPaths(INVOICE, { prefix: 'result' }).map((p) => p.path)).toContain('result.lines[0].amount');
  });

  it('follows local $ref into $defs and guards a self-referencing schema', () => {
    const schema: SchemaNode = {
      type: 'object',
      $defs: { money: { type: 'object', properties: { amount: { type: 'number' }, code: { type: 'string' } } }, node: { type: 'object', properties: { next: { $ref: '#/$defs/node' }, label: { type: 'string' } } } },
      properties: { price: { $ref: '#/$defs/money' }, chain: { $ref: '#/$defs/node' } },
    };
    const paths = listSchemaPaths(schema).map((p) => p.path);
    expect(paths).toContain('price.amount');
    expect(paths).toContain('chain.label');
    expect(paths).toContain('chain.next.label');
    expect(paths.length).toBeLessThan(40);
  });

  it('merges allOf, and offers anyOf/oneOf object branches as not required', () => {
    const schema: SchemaNode = {
      allOf: [{ type: 'object', required: ['a'], properties: { a: { type: 'string' } } }, { type: 'object', properties: { b: { type: 'integer' } } }],
      oneOf: [{ type: 'object', properties: { c: { type: 'boolean' } } }, { type: 'object', properties: { d: { type: 'string' } } }],
    };
    const byPath = new Map(listSchemaPaths(schema).map((p) => [p.path, p]));
    expect(byPath.get('a')).toMatchObject({ type: 'string', required: true });
    expect(byPath.get('b')).toMatchObject({ type: 'integer' });
    expect(byPath.get('c')).toMatchObject({ type: 'boolean', required: false });
    expect(byPath.get('d')).toMatchObject({ type: 'string', required: false });
  });

  it('caps the number of paths', () => {
    const properties = Object.fromEntries(Array.from({ length: 500 }, (_, i) => [`f${i}`, { type: 'string' }]));
    expect(listSchemaPaths({ type: 'object', properties })).toHaveLength(MAX_SCHEMA_PATHS);
  });

  it('returns nothing for a schema with no properties', () => {
    expect(listSchemaPaths({ type: 'string' })).toEqual([]);
  });
});

describe('typeOf', () => {
  it('reads type, a type list (ignoring null), and infers from properties, items and enum', () => {
    expect(typeOf({}, { type: 'integer' })).toBe('integer');
    expect(typeOf({}, { type: ['null', 'string'] })).toBe('string');
    expect(typeOf({}, { properties: {} })).toBe('object');
    expect(typeOf({}, { items: { type: 'string' } })).toBe('array');
    expect(typeOf({}, { enum: ['a', 'b'] })).toBe('string');
    expect(typeOf({}, { enum: [1, 2] })).toBe('integer');
  });

  it('settles anyOf only when every branch agrees, and is unknown when it does not say', () => {
    expect(typeOf({}, { anyOf: [{ type: 'string' }, { type: 'string', minLength: 1 }] })).toBe('string');
    expect(typeOf({}, { anyOf: [{ type: 'string' }, { type: 'number' }] })).toBeUndefined();
    expect(typeOf({}, {})).toBeUndefined();
  });
});

describe('typeAtPath', () => {
  it('walks names and indexes and is unknown once the schema stops describing the path', () => {
    expect(typeAtPath(INVOICE, [{ name: 'total' }])).toBe('number');
    expect(typeAtPath(INVOICE, [{ name: 'lines' }, { index: 0 }, { name: 'amount' }])).toBe('number');
    expect(typeAtPath(INVOICE, [{ name: 'address' }, { name: 'city' }])).toBe('string');
    expect(typeAtPath(INVOICE, [{ name: 'nope' }])).toBeUndefined();
    expect(typeAtPath(INVOICE, [{ name: 'vendor' }, { name: 'deeper' }])).toBeUndefined();
    expect(typeAtPath(INVOICE, [{ name: 'vendor' }, { index: 0 }])).toBeUndefined();
  });
});

describe('typesCompatible', () => {
  it('accepts equal types, integer with number either way, and anything unknown', () => {
    expect(typesCompatible('string', 'string')).toBe(true);
    expect(typesCompatible('integer', 'number')).toBe(true);
    expect(typesCompatible('number', 'integer')).toBe(true);
    expect(typesCompatible(undefined, 'string')).toBe(true);
    expect(typesCompatible('string', undefined)).toBe(true);
  });

  it('rejects different types', () => {
    expect(typesCompatible('string', 'number')).toBe(false);
    expect(typesCompatible('object', 'array')).toBe(false);
    expect(typesCompatible('boolean', 'string')).toBe(false);
  });
});
