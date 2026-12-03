/**
 * File: nodeTypeParity.test.ts
 * Added 2026-11-14 (build-connector-operations-catalog). The parity gate between Workflow Studio's node type registry
 * and the server's node type descriptors. The committed fixture `studio/nodeTypes.server.json` is exported by the
 * backend's descriptor test (`NODE_TYPE_FIXTURE_UPDATE=1`), so it is the server's list. This test fails when the
 * registry and the fixture disagree on the node type keys, their order, display name, canvas category or palette
 * group, or on the properties Studio edits: every descriptor property flagged `editableInStudio` must be a registry
 * property with the same type, required flag, role, bindable flag, default and allowed values; a property flagged not
 * editable must not be a registry property; and the registry must offer no property the descriptor does not list,
 * except the three retry keys (MaxAttempts, BackoffSeconds, TimeoutSeconds), which the descriptors document under
 * `behaviour` and which Studio must offer exactly when `behaviour.retrySupported` is true.
 *
 * There is no allow-list: the server descriptors are the source of truth (owner decision 2026-11-15) and Studio
 * matches them exactly, so any disagreement fails the test.
 */
import { describe, expect, it } from 'vitest';
import serverNodeTypes from '../../nodeTypes.server.json';
import type { NodeTypeDescriptor } from '@/shared/api/INodeTypeReferenceClient';
import type { INodeTypeDefinition } from './INodeTypeDefinition';
import { groupTitleOf } from './paletteGrouping';
import { buildNodeTypeRegistry } from './registry';
import { RETRY_POLICY_SCHEMA } from './retryPolicy';

const server = serverNodeTypes as unknown as NodeTypeDescriptor[];
/** The registry as Studio builds it with the one connector that has a runtime (HttpApi). */
const registry = buildNodeTypeRegistry(['HttpApi']);
const RETRY_KEYS = Object.keys(RETRY_POLICY_SCHEMA);

/**
 * Lists every disagreement between one descriptor and its Studio definition.
 * @param descriptor The server descriptor.
 * @param definition The Studio definition, or undefined when Studio has none.
 * @returns One sentence per disagreement; empty when they agree.
 * @remarks Steps: compare display name, category and palette group; compare the set of Studio properties with the editable descriptor properties (retry keys aside, which must follow `retrySupported`); for each shared property compare type, required, role, bindable, default and allowed values; flag a not-editable property Studio offers.
 */
function disagreements(descriptor: NodeTypeDescriptor, definition: INodeTypeDefinition | undefined): string[] {
  const key = descriptor.key;
  if (!definition) return [`${key}: Studio has no definition`];
  const out: string[] = [];
  if (definition.displayName !== descriptor.displayName) out.push(`${key} display name: Studio ${definition.displayName}, server ${descriptor.displayName}`);
  if (definition.category !== descriptor.category) out.push(`${key} category: Studio ${definition.category}, server ${descriptor.category}`);
  if (groupTitleOf(definition) !== descriptor.group) out.push(`${key} palette group: Studio ${groupTitleOf(definition)}, server ${descriptor.group}`);

  const schema = definition.getPropertySchema();
  const editable = descriptor.properties.filter((p) => p.editableInStudio);
  // A retry key the descriptor lists itself as a property (the Router lists TimeoutSeconds) is compared like any property; the others follow `retrySupported`.
  const listed = RETRY_KEYS.filter((k) => editable.some((p) => p.name === k));
  const studioKeys = Object.keys(schema).filter((k) => !RETRY_KEYS.includes(k) || listed.includes(k));
  for (const name of editable.map((p) => p.name)) if (!studioKeys.includes(name)) out.push(`${key}.${name}: descriptor says editable in Studio, Studio has no such property`);
  for (const name of studioKeys) if (!editable.some((p) => p.name === name)) out.push(`${key}.${name}: Studio offers a property the descriptor does not list as editable`);

  const retryChecked = RETRY_KEYS.filter((k) => !listed.includes(k));
  const studioHasRetry = retryChecked.every((k) => k in schema);
  const studioHasSomeRetry = retryChecked.some((k) => k in schema);
  if (studioHasSomeRetry !== descriptor.behaviour.retrySupported || (studioHasSomeRetry && !studioHasRetry)) {
    out.push(`${key} retry keys: Studio offers ${studioHasSomeRetry}, descriptor retrySupported ${descriptor.behaviour.retrySupported}`);
  }

  for (const p of editable) {
    const s = schema[p.name];
    if (!s) continue;
    if (s.type !== p.type) out.push(`${key}.${p.name} type: Studio ${s.type}, server ${p.type}`);
    if (!!s.required !== p.required) out.push(`${key}.${p.name} required: Studio ${!!s.required}, server ${p.required}`);
    if (s.role !== p.role) out.push(`${key}.${p.name} role: Studio ${s.role}, server ${p.role}`);
    if (!!s.bindable !== p.bindable) out.push(`${key}.${p.name} bindable: Studio ${!!s.bindable}, server ${p.bindable}`);
    if ((s.default ?? null) !== p.defaultValue) out.push(`${key}.${p.name} default: Studio ${s.default}, server ${p.defaultValue}`);
    if (JSON.stringify(s.enumValues ?? null) !== JSON.stringify(p.allowedValues)) out.push(`${key}.${p.name} allowed values: Studio ${JSON.stringify(s.enumValues)}, server ${JSON.stringify(p.allowedValues)}`);
  }
  for (const p of descriptor.properties.filter((x) => !x.editableInStudio)) {
    if (schema[p.name]) out.push(`${key}.${p.name}: flagged not editable in Studio but Studio offers it`);
  }
  return out;
}

describe('node type parity: Studio registry versus the server descriptors', () => {
  it('has exactly the same node type keys, in the same palette order', () => {
    expect([...registry.keys()]).toEqual(server.map((d) => d.key));
  });

  it.each(server.map((d) => [d.key, d] as const))('%s agrees with its descriptor, exactly', (key, descriptor) => {
    expect(disagreements(descriptor, registry.get(key))).toEqual([]);
  });

  it('would catch a drift: a changed category, a missing property and a wrong required flag are all reported', () => {
    const base = server.find((d) => d.key === 'toolkit.http')!;
    const definition = registry.get('toolkit.http');
    const drifted: NodeTypeDescriptor = {
      ...base,
      category: 'control',
      properties: [...base.properties.filter((p) => p.name !== 'Body'), { ...base.properties.find((p) => p.name === 'Url')!, name: 'Extra' }].map((p) => (p.name === 'Method' ? { ...p, required: true } : p)),
    };
    const found = disagreements(drifted, definition);
    expect(found).toEqual(
      expect.arrayContaining([
        'toolkit.http category: Studio action, server control',
        'toolkit.http.Extra: descriptor says editable in Studio, Studio has no such property',
        'toolkit.http.Body: Studio offers a property the descriptor does not list as editable',
        'toolkit.http.Method required: Studio false, server true',
      ]),
    );
  });
});
