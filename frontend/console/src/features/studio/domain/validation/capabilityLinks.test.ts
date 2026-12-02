// File: capabilityLinks.test.ts
// Added 2026-12-02 (build-capabilities-17d). Tests the link warning an agent step gets when its pinned version uses a connection the project has
// no approved link to: one warning per step and connection, the same sentence the Can use list shows, a request that is waiting says so, a link that
// is not known (no project, links unreadable) and a capability with no connection are never reported, a warning is never blocking, and the
// GraphValidator includes it.

import { describe, expect, it } from 'vitest';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { GraphValidator } from './GraphValidator';
import { CAPABILITY_NOT_LINKED_CODE, capabilityLinkWarnings, linkWarningText, needsLink, type CapabilityUseItem, type CapabilityUseModel } from './capabilityLinks';

const V1 = '22222222-2222-2222-2222-222222222221';
const V2 = '22222222-2222-2222-2222-222222222222';

/** An item, overridable. */
function item(over: Partial<CapabilityUseItem> = {}): CapabilityUseItem {
  return { capabilityKey: 'webby', capabilityName: 'Browser', connectionId: 'c1', connectionName: 'Vendor Portal', link: 'missing', ...over };
}

/** A graph with two agent steps pinned to V1 and V2, and a plain step. */
function graph(): WorkflowGraph {
  return {
    startNodeId: 'a',
    nodes: [
      { nodeId: 'a', nodeType: 'agent.invoke', properties: { AgentId: 'x', AgentVersionId: V1 } },
      { nodeId: 'b', nodeType: 'agent.invoke', properties: { AgentId: 'x', AgentVersionId: V2 } },
      { nodeId: 'c', nodeType: 'agent.invoke', properties: { AgentId: 'x' } },
    ],
    edges: [],
  };
}

const model = (entries: Record<string, CapabilityUseItem[]>): CapabilityUseModel => ({ byVersion: new Map(Object.entries(entries)) });

describe('linkWarningText', () => {
  it('names the connection and says a request is waiting when one is', () => {
    expect(linkWarningText(item())).toBe('This project has no approved link to Vendor Portal.');
    expect(linkWarningText(item({ link: 'waiting' }))).toBe('This project has no approved link to Vendor Portal. A request is waiting for approval.');
    expect(linkWarningText(item({ connectionName: null }))).toBe('This project has no approved link to this connection.');
  });

  it('shows no id: only the connection name', () => {
    expect(linkWarningText(item({ connectionId: 'c1111111-0000-0000-0000-000000000001' }))).not.toContain('c1111111');
  });
});

describe('capabilityLinkWarnings', () => {
  it('reports a missing or waiting link on the step that uses it, as a warning, never blocking', () => {
    const issues = capabilityLinkWarnings(graph(), model({ [V1]: [item(), item({ capabilityKey: 'datastore', connectionName: 'DemoLab ERP', link: 'approved' })], [V2]: [item({ link: 'waiting', connectionName: 'Partner Portal' })] }));
    expect(issues).toHaveLength(2);
    expect(issues[0]).toMatchObject({ severity: 'warning', code: CAPABILITY_NOT_LINKED_CODE, nodeId: 'a', message: 'This project has no approved link to Vendor Portal.' });
    expect(issues[1]).toMatchObject({ severity: 'warning', nodeId: 'b', message: 'This project has no approved link to Partner Portal. A request is waiting for approval.' });
    expect(issues.every((i) => i.severity !== 'blocking')).toBe(true);
  });

  it('never reports an approved link, an unknown link, a capability with no connection, a step with no pin or a version it does not know', () => {
    const quiet = model({ [V1]: [item({ link: 'approved' }), item({ capabilityKey: 'maths', connectionId: null, connectionName: null, link: 'none' }), item({ capabilityKey: 'other', link: 'unknown' })] });
    expect(capabilityLinkWarnings(graph(), quiet)).toEqual([]);
    expect(capabilityLinkWarnings(graph(), model({}))).toEqual([]);
    expect(capabilityLinkWarnings(graph(), undefined)).toEqual([]);
  });

  it('says exactly what the Can use list says: both come from the same items and sentence', () => {
    const missing = item();
    expect(needsLink(missing)).toBe(true);
    expect(capabilityLinkWarnings(graph(), model({ [V1]: [missing] }))[0].message).toBe(linkWarningText(missing));
  });
});

describe('GraphValidator with capability use', () => {
  it('includes the link warning, and gives none without a model', () => {
    const registry = buildNodeTypeRegistry([]);
    const withModel = new GraphValidator(registry, { capabilityUse: model({ [V1]: [item()] }) }).validate(graph()).filter((i) => i.code === CAPABILITY_NOT_LINKED_CODE);
    expect(withModel).toHaveLength(1);
    expect(withModel[0]).toMatchObject({ severity: 'warning', nodeId: 'a' });
    expect(new GraphValidator(registry).validate(graph()).filter((i) => i.code === CAPABILITY_NOT_LINKED_CODE)).toEqual([]);
  });
});
