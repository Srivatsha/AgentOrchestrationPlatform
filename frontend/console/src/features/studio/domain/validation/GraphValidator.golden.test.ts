// File: GraphValidator.golden.test.ts
// The golden-file test suite component-technical-specification.md §2's own Testing checklist and
// this chunk's Definition of Done both require: "a fixed set of sample graphs with known
// validation outcomes (valid, unreachable node, exit-less cycle), regression-tested on every
// validator change." Five cases: the real atlas §02 graph (must validate clean - the chunk's
// single most important proof), an unreachable node, an exit-less cycle (the literal-reading
// rejection case cycleExitRule.ts's header warns against), a cycle saved ONLY by a non-Always
// escape edge (proves Architect decision (1) is actually implemented, not just documented), and a
// cycle saved ONLY by an explicit MaxIterations cap with no non-Always escape at all (proves the
// "or" branch of the same rule).

import { describe, expect, it } from 'vitest';
import { ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES, ATLAS_SAMPLE_GRAPH } from '../__fixtures__/atlasSampleGraph';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { GraphValidator } from './GraphValidator';

const registry = buildNodeTypeRegistry(ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES);
const validator = new GraphValidator(registry);

/** Runs the real GraphValidator against the given graph and returns just the blocking issue codes, so each golden case below can assert "contains"/"does not contain" without repeating the full validate-then-filter-then-map boilerplate. */
function blockingCodes(graph: WorkflowGraph): string[] {
  return validator
    .validate(graph)
    .filter((issue) => issue.severity === 'blocking')
    .map((issue) => issue.code);
}

describe('GraphValidator golden files', () => {
  it('GOLDEN 1 (valid): the real atlas §02 / WorkflowReplayTests graph validates with zero blocking issues', () => {
    expect(blockingCodes(ATLAS_SAMPLE_GRAPH)).toEqual([]);
  });

  it('GOLDEN 2 (unreachable node): a node with no inbound path from startNodeId is reported', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'toolkit.http', properties: { Url: 'https://example.test' } },
        { nodeId: 'B', nodeType: 'terminal', properties: {} },
        { nodeId: 'Orphan', nodeType: 'terminal', properties: {} },
      ],
      edges: [{ edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' }],
    };

    const codes = blockingCodes(graph);
    expect(codes).toContain('UNREACHABLE_NODE');
    expect(validator.validate(graph).find((i) => i.code === 'UNREACHABLE_NODE')?.nodeId).toBe('Orphan');
  });

  it('GOLDEN 3 (exit-less cycle): a cycle with no non-Always escape and no MaxIterations cap is blocking - this is the literal-reading rejection case cycleExitRule.ts warns against', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
        { nodeId: 'B', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'B', toNodeId: 'A', conditionType: 'Always' },
      ],
    };

    const codes = blockingCodes(graph);
    expect(codes).toContain('CYCLE_NO_EXIT');
    // This graph also has no reachable terminal - both findings must be present simultaneously.
    expect(codes).toContain('NO_TERMINAL_NODE');
  });

  it('GOLDEN 4 (cycle saved by a non-Always escape edge only): matches the real atlas shape exactly - Architect decision (1)', () => {
    // Identical structure to the real DataValidDecision loop, with no MaxIterations property
    // anywhere - the ONLY thing preventing CYCLE_NO_EXIT is the OnSuccess escape edge leaving the
    // cycle, which is not itself a cycle-internal edge under the spec's literal wording.
    const codes = blockingCodes(ATLAS_SAMPLE_GRAPH);
    expect(codes).not.toContain('CYCLE_NO_EXIT');
  });

  it('GOLDEN 5 (cycle saved by an explicit MaxIterations cap only, no non-Always escape at all): proves the "or" branch independently', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'decision', properties: { Field: 'x', Operator: 'Equals', ExpectedValue: 'y', MaxIterations: '5' } },
        { nodeId: 'B', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
        { nodeId: 'End', nodeType: 'terminal', properties: {} },
      ],
      // A -Always-> B -Always-> A (the cycle) ; A -Always-> End (the only way out, but it is
      // "Always", so condition (a) of the rule is NOT satisfied - only the MaxIterations cap on A
      // saves this cycle).
      edges: [
        { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'B', toNodeId: 'A', conditionType: 'Always' },
        { edgeId: 'e3', fromNodeId: 'A', toNodeId: 'End', conditionType: 'Always' },
      ],
    };

    expect(blockingCodes(graph)).not.toContain('CYCLE_NO_EXIT');
  });

  it('control: removing the atlas graph\'s only escape edge\'s non-Always condition (making it Always too) WOULD fail, proving GOLDEN 4 is actually load-bearing, not accidentally passing', () => {
    const brokenGraph: WorkflowGraph = {
      ...ATLAS_SAMPLE_GRAPH,
      edges: ATLAS_SAMPLE_GRAPH.edges.map((e) => (e.edgeId === 'e-decision-approval' ? { ...e, conditionType: 'Always' as const } : e)),
    };

    expect(blockingCodes(brokenGraph)).toContain('CYCLE_NO_EXIT');
  });

  describe('agent.invoke pins', () => {
    const AGENT = '11111111-1111-1111-1111-111111111111';
    const VERSION = '22222222-2222-2222-2222-222222222222';

    /** A minimal valid graph: start -> agent -> end, with the agent node's properties supplied by the case. */
    function agentGraph(properties: Record<string, string>): WorkflowGraph {
      return {
        startNodeId: 'A',
        nodes: [
          { nodeId: 'A', nodeType: 'agent.invoke', properties },
          { nodeId: 'End', nodeType: 'terminal', properties: {} },
        ],
        edges: [{ edgeId: 'e1', fromNodeId: 'A', toNodeId: 'End', conditionType: 'Always' }],
      };
    }

    it('GOLDEN 6 (valid agent reference): a pinned agent version validates with zero blocking issues', () => {
      expect(blockingCodes(agentGraph({ AgentId: AGENT, AgentVersionId: VERSION }))).toEqual([]);
    });

    it('GOLDEN 7 (missing agent reference): no AgentId and no AgentVersionId is blocking, once per absent key', () => {
      const issues = validator.validate(agentGraph({})).filter((i) => i.code === 'AGENT_REFERENCE_MISSING');
      expect(issues).toHaveLength(2);
      expect(issues.every((i) => i.nodeId === 'A' && i.severity === 'blocking')).toBe(true);
      expect(blockingCodes(agentGraph({ AgentId: AGENT }))).toContain('AGENT_REFERENCE_MISSING');
    });

    it('rejects an id that is not a GUID', () => {
      expect(blockingCodes(agentGraph({ AgentId: 'latest', AgentVersionId: VERSION }))).toContain('AGENT_REFERENCE_INVALID');
    });

    it('GOLDEN 8 (unpublished pin): a Draft pin is blocking when the catalog answer is supplied', () => {
      const pinned = new GraphValidator(registry, { agentVersionPins: new Map([[VERSION, 'draft' as const]]) });
      const codes = pinned.validate(agentGraph({ AgentId: AGENT, AgentVersionId: VERSION })).filter((i) => i.severity === 'blocking').map((i) => i.code);
      expect(codes).toContain('AGENT_VERSION_NOT_PUBLISHED');
    });

    it('a pin the catalog does not know is blocking, a Published pin is clean, and no catalog answer skips the check', () => {
      const graph = agentGraph({ AgentId: AGENT, AgentVersionId: VERSION.toUpperCase() });
      const codesFor = (status: 'published' | 'not-found' | undefined) =>
        new GraphValidator(registry, status ? { agentVersionPins: new Map([[VERSION, status]]) } : undefined)
          .validate(graph)
          .map((i) => i.code);
      expect(codesFor('not-found')).toContain('AGENT_VERSION_NOT_FOUND');
      expect(codesFor('published')).toEqual([]);
      expect(codesFor(undefined)).toEqual([]);
    });
  });
});
