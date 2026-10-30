// File: serializationRoundTrip.test.ts
// Proves Architect decision (2) of this chunk's dispatch brief: "everything the client validator
// depends on either survives serialization into SaveDraftHttpRequest's shape, or is a pure
// authoring-time gate needing no persistence." Two things this suite actually checks, not just
// asserts by assertion:
//   1. The real atlas §02 graph's validation result is byte-for-byte identical before and after a
//      full JSON.stringify/JSON.parse round trip through the exact wire shape - proving the trip
//      is lossless for everything the validator reads.
//   2. A graph relying on an explicit MaxIterations cap (GraphValidator golden case 5) ALSO
//      survives the round trip identically - the specific property Architect decision (2) is
//      about, since it lives in a node's properties bag (which SaveDraftHttpRequest's
//      GraphNodeHttpDto.Properties carries) rather than an edge field (which GraphEdgeHttpDto has
//      no slot for at all).

import { describe, expect, it } from 'vitest';
import { ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES, ATLAS_SAMPLE_GRAPH } from '../__fixtures__/atlasSampleGraph';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { GraphValidator } from '../validation/GraphValidator';
import { fromSaveDraftHttpRequest, toSaveDraftHttpRequest } from './graphDocumentMapper';

const registry = buildNodeTypeRegistry(ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES);
const validator = new GraphValidator(registry);

/** Simulates the real network boundary: serialize to JSON text, then parse it back - not just an object spread, which would hide a field that fails to survive actual JSON transport. */
function roundTripThroughRealJson(graph: WorkflowGraph): WorkflowGraph {
  const wireJson = toSaveDraftHttpRequest(graph, '00000000-0000-0000-0000-000000000001');
  const transported = JSON.parse(JSON.stringify(wireJson));
  return fromSaveDraftHttpRequest(transported);
}

describe('SaveDraftHttpRequest round trip', () => {
  it('matches the exact real wire field names (nodeId/nodeType/displayName/properties, edgeId/fromNodeId/toNodeId/conditionType, authorId/startNodeId)', () => {
    const wireJson = toSaveDraftHttpRequest(ATLAS_SAMPLE_GRAPH, '00000000-0000-0000-0000-000000000001');

    expect(Object.keys(wireJson).sort()).toEqual(['authorId', 'edges', 'nodes', 'startNodeId'].sort());
    expect(Object.keys(wireJson.nodes[0]).sort()).toEqual(['displayName', 'nodeId', 'nodeType', 'properties'].sort());
    expect(Object.keys(wireJson.edges[0]).sort()).toEqual(['conditionType', 'edgeId', 'fromNodeId', 'toNodeId'].sort());
  });

  it('the real atlas §02 graph validates identically before and after a real JSON round trip', () => {
    const before = validator.validate(ATLAS_SAMPLE_GRAPH);
    const after = validator.validate(roundTripThroughRealJson(ATLAS_SAMPLE_GRAPH));

    expect(after).toEqual(before);
    expect(before.filter((i) => i.severity === 'blocking')).toEqual([]);
  });

  it('a node-level MaxIterations cap (Architect decision (2)) survives the round trip and keeps the cycle valid', () => {
    const graphWithCap: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'decision', properties: { Field: 'x', Operator: 'Equals', ExpectedValue: 'y', MaxIterations: '5' } },
        { nodeId: 'B', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
        { nodeId: 'End', nodeType: 'terminal', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'B', toNodeId: 'A', conditionType: 'Always' },
        { edgeId: 'e3', fromNodeId: 'A', toNodeId: 'End', conditionType: 'Always' },
      ],
    };

    const roundTripped = roundTripThroughRealJson(graphWithCap);

    // The literal property survived, under the literal key, as a string - exactly what a real
    // GraphNodeHttpDto.Properties (Dictionary<string,string>) round trip guarantees.
    expect(roundTripped.nodes.find((n) => n.nodeId === 'A')?.properties.MaxIterations).toBe('5');

    const codes = validator.validate(roundTripped).map((i) => i.code);
    expect(codes).not.toContain('CYCLE_NO_EXIT');
  });
});
