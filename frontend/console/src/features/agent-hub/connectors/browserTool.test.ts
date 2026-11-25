/**
 * File: browserTool.test.ts
 * Added 2026-11-19 (build-browser-engine). Unit tests for the browser tool helpers: declared parameters read from a catalog
 * input schema, the secure reference read back from stored fixed parameters, the allowed host taken from the start URL, the
 * closed-schema preview (fixed names, the secure reference and `text` removed; nothing else accepted) and the manifest a new
 * Browser definition sends (no operations).
 */
import { describe, expect, it } from 'vitest';
import { allowedHostOf, browserDefinitionManifest, previewModelSchema, readSchemaParameters, secureTextRefFromJson } from './browserTool';

const TYPE_INTO = JSON.stringify({
  type: 'object',
  additionalProperties: false,
  required: ['target'],
  properties: {
    target: { type: 'string', description: 'Which element.' },
    text: { type: 'string' },
    secureTextRef: { type: 'object', properties: { credentialScope: { type: 'string' } } },
    timeoutMs: { type: 'integer' },
    clear: { type: 'boolean' },
    options: { type: 'object' },
    mode: { type: 'string', enum: ['a', 'b'] },
  },
});

describe('readSchemaParameters', () => {
  it('lists scalar parameters only and never the secure reference', () => {
    const names = readSchemaParameters(TYPE_INTO).map((p) => p.name);
    expect(names).toEqual(['target', 'text', 'timeoutMs', 'clear', 'mode']);
  });

  it('reads type, required and enum', () => {
    const params = readSchemaParameters(TYPE_INTO);
    expect(params.find((p) => p.name === 'target')).toMatchObject({ required: true, type: 'string' });
    expect(params.find((p) => p.name === 'mode')?.enumValues).toEqual(['a', 'b']);
    expect(params.find((p) => p.name === 'timeoutMs')?.type).toBe('integer');
  });

  it('returns nothing for text that is not a schema', () => {
    expect(readSchemaParameters('{bad')).toEqual([]);
  });
});

describe('secureTextRefFromJson', () => {
  it('reads the Credential asset reference', () => {
    expect(secureTextRefFromJson('{"secureTextRef":{"credentialAsset":"web-login","field":"username"}}')).toEqual({ credentialAsset: 'web-login', field: 'username' });
  });

  it('reads the scope name and field', () => {
    expect(secureTextRefFromJson('{"secureTextRef":{"credentialScope":"web-login","field":"username"}}')).toEqual({ credentialAsset: '', field: 'username', legacyScope: 'web-login' });
  });

  it('defaults an unknown field to password and ignores a missing reference', () => {
    expect(secureTextRefFromJson('{"secureTextRef":{"credentialScope":"s"}}')?.field).toBe('password');
    expect(secureTextRefFromJson('{"target":"#a"}')).toBeNull();
    expect(secureTextRefFromJson(null)).toBeNull();
    expect(secureTextRefFromJson('{bad')).toBeNull();
  });
});

describe('allowedHostOf', () => {
  it('takes the host of the start URL', () => {
    expect(allowedHostOf('https://portal.example.com:8443/login?x=1')).toBe('portal.example.com');
  });

  it('is empty for nothing or a bad URL', () => {
    expect(allowedHostOf(undefined)).toBe('');
    expect(allowedHostOf('not a url')).toBe('');
  });
});

describe('previewModelSchema', () => {
  it('removes fixed names, the secure reference and, for secure text, text; and closes the schema', () => {
    const out = JSON.parse(previewModelSchema(TYPE_INTO, ['target'], true));
    expect(Object.keys(out.properties)).toEqual(['timeoutMs', 'clear', 'options', 'mode']);
    expect(out.additionalProperties).toBe(false);
    expect(out.required).toBeUndefined();
  });

  it('keeps text for a tool without secure text and still hides the secure reference', () => {
    const out = JSON.parse(previewModelSchema(TYPE_INTO, [], false));
    expect(Object.keys(out.properties)).toContain('text');
    expect(Object.keys(out.properties)).not.toContain('secureTextRef');
    expect(out.required).toEqual(['target']);
  });

  it('returns unparseable text unchanged', () => {
    expect(previewModelSchema('{bad', [], false)).toBe('{bad');
  });
});

describe('browserDefinitionManifest', () => {
  it('has the Browser engine, the playwright provider, no auth and no operations', () => {
    const m = browserDefinitionManifest('Portal', '') as Record<string, unknown>;
    expect(m.engine).toBe('Browser');
    expect(m.provider).toBe('playwright');
    expect(m.operations).toEqual([]);
    expect(m.auth).toEqual({ type: 'none' });
    expect((m.display as { name: string }).name).toBe('Portal');
  });
});
