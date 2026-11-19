/**
 * File: versionDiff.test.ts
 * Added 2026-11-13 (build-library-console). Unit tests for the pure version comparison helpers (line diff and
 * field diffs) and for the publish-failure classifier that words the 409, 428 and 400 refusals.
 */
import { describe, expect, it } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { agentVersion, toolVersion } from '@/shared/test/agentHubFixtures';
import { describeCatalogFailure } from './publishErrors';
import { agentFieldChanges, diffLines, normaliseSchema, schemaDiff, toolFieldChanges } from './versionDiff';

describe('diffLines', () => {
  it('marks unchanged, added and removed lines in reading order', () => {
    expect(diffLines('a\nb\nc', 'a\nx\nc')).toEqual([
      { kind: 'same', text: 'a' },
      { kind: 'del', text: 'b' },
      { kind: 'add', text: 'x' },
      { kind: 'same', text: 'c' },
    ]);
  });

  it('handles pure additions, pure removals and identical text', () => {
    expect(diffLines('a', 'a\nb').map((l) => l.kind)).toEqual(['same', 'add']);
    expect(diffLines('a\nb', 'a').map((l) => l.kind)).toEqual(['same', 'del']);
    expect(diffLines('same', 'same').every((l) => l.kind === 'same')).toBe(true);
  });
});

describe('agentFieldChanges', () => {
  it('lists changed fields and the tool allow-list difference, and ignores equal fields', () => {
    const from = agentVersion({ toolVersionIds: ['T1', 'T2'] });
    const to = agentVersion({ modelAlias: null, maxIterations: 20, toolVersionIds: ['t2', 'T3'] });
    const changes = agentFieldChanges(from, to, (id) => `tool ${id}`);
    expect(changes.map((c) => c.label)).toEqual(['Model alias', 'Max iterations', 'Tools']);
    expect(changes[0]).toMatchObject({ from: 'standard', to: '(default)' });
    expect(changes[2]).toMatchObject({ from: 'removed tool T1', to: 'added tool T3' });
    expect(agentFieldChanges(from, from, (id) => id)).toEqual([]);
  });
});

describe('schema diffs (build-agent-contracts)', () => {
  it('normalises a schema so formatting alone is never a change, and names a missing one', () => {
    expect(normaliseSchema(null)).toBe('(no schema)');
    expect(normaliseSchema('  ')).toBe('(no schema)');
    expect(normaliseSchema('{"a":1}')).toBe('{\n  "a": 1\n}');
    expect(normaliseSchema('not json')).toBe('not json');
    expect(schemaDiff('{"a":1}', '{ "a" : 1 }').every((l) => l.kind === 'same')).toBe(true);
  });

  it('diffs two schemas line by line, including adding one to an agent that had none', () => {
    const lines = schemaDiff('{"type":"object","properties":{"a":{"type":"string"}}}', '{"type":"object","properties":{"a":{"type":"number"}}}');
    expect(lines.filter((l) => l.kind === 'del').map((l) => l.text.trim())).toEqual(['"type": "string"']);
    expect(lines.filter((l) => l.kind === 'add').map((l) => l.text.trim())).toEqual(['"type": "number"']);
    expect(schemaDiff(null, '{"a":1}').some((l) => l.kind === 'add')).toBe(true);
    expect(schemaDiff(null, '{"a":1}').some((l) => l.kind === 'del' && l.text === '(no schema)')).toBe(true);
  });

  it('puts both schemas into the field changes as a one-word summary', () => {
    const none = agentVersion();
    const declared = agentVersion({ inputSchemaJson: '{"type":"object"}', outputSchemaJson: '{"type":"object"}' });
    const changed = agentVersion({ inputSchemaJson: '{"type":"object","required":[]}', outputSchemaJson: null });
    expect(agentFieldChanges(none, declared, (id) => id)).toEqual([
      { label: 'Input schema', from: 'none', to: 'declared' },
      { label: 'Output schema', from: 'none', to: 'declared' },
    ]);
    expect(agentFieldChanges(declared, changed, (id) => id)).toEqual([
      { label: 'Input schema', from: 'declared', to: 'changed' },
      { label: 'Output schema', from: 'declared', to: 'removed' },
    ]);
    expect(agentFieldChanges(declared, declared, (id) => id)).toEqual([]);
  });
});

describe('toolFieldChanges', () => {
  it('lists connector, side effect and credential name changes', () => {
    const changes = toolFieldChanges(toolVersion(), toolVersion({ connectorType: 'Sql', sideEffect: 'Write', credentialTargetType: 'Db', credentialScopeName: 'rw' }));
    expect(changes.map((c) => c.label)).toEqual(['Connector', 'Changes data', 'Credential target type', 'Credential scope name']);
    expect(changes[3]).toMatchObject({ from: '(none)', to: 'rw' });
  });
});

describe('describeCatalogFailure', () => {
  it('tells a stale 409 (reload), a maker-checker 409 (no reload) and a plain conflict apart', () => {
    const stale = describeCatalogFailure(new ApiError('The version changed after it was reviewed; reload it', 409, 'already-resolved'), 'publish');
    expect(stale).toMatchObject({ kind: 'stale', reload: true });
    const maker = describeCatalogFailure(new ApiError('so a different person must publish it', 409, 'already-resolved'), 'publish');
    expect(maker).toMatchObject({ kind: 'maker-checker', reload: false });
    expect(maker.message).toContain('different person');
    expect(describeCatalogFailure(new ApiError('The agent is archived.', 409, 'already-resolved'), 'publish')).toMatchObject({ kind: 'conflict', message: 'The agent is archived.' });
  });

  it('words 428, 400 (with the server detail), 403, 404 and network failures', () => {
    expect(describeCatalogFailure(new ApiError('x', 428, 'unknown'), 'publish')).toMatchObject({ kind: 'precondition', reload: true });
    const invalid = new ApiError('The request is invalid.', 400, 'validation');
    invalid.detail = 'SystemInstructions is required.';
    expect(describeCatalogFailure(invalid, 'save').message).toContain('SystemInstructions is required.');
    expect(describeCatalogFailure(new ApiError('x', 403, 'forbidden'), 'archive this tool').message).toBe('You do not have permission to archive this tool.');
    expect(describeCatalogFailure(new ApiError('x', 404, 'not-found'), 'save').kind).toBe('not-found');
    expect(describeCatalogFailure(new ApiError('offline', null, 'network'), 'save').kind).toBe('network');
    expect(describeCatalogFailure(new Error('boom'), 'save')).toMatchObject({ kind: 'unknown', message: 'Could not save.' });
  });
});
