// File: graphDocumentMapper.ts
// The WorkflowGraph <-> real wire shape mapper - the one place this chunk's "Publish flow calling
// build-workflow-registry's save-draft API" deliverable actually touches the wire. The target
// shape is SaveDraftHttpRequest (src/WorkflowRegistry/AgentPlatform.WorkflowRegistry.Api/Contracts/
// SaveDraftHttpRequest.cs) field-for-field: { authorId, startNodeId, nodes: [{ nodeId, nodeType,
// displayName, properties }], edges: [{ edgeId, fromNodeId, toNodeId, conditionType }] }. Kept in
// its own file, separate from publishClient.ts (the HTTP call itself) and separate from types.ts
// (the in-memory model), per SRP - this module's only job is the shape translation, independently
// testable (serializationRoundTrip.test.ts) without any network code in the loop.

import type { WorkflowGraph } from '../types';

/** The exact wire shape SaveDraftHttpRequest deserializes from - JSON property names match the C# DTO's own JSON-serialized names (camelCase, ASP.NET Core's default). */
export interface SaveDraftHttpRequestJson {
  authorId: string;
  startNodeId: string;
  nodes: Array<{
    nodeId: string;
    nodeType: string;
    displayName?: string;
    properties: Record<string, string>;
  }>;
  edges: Array<{
    edgeId: string;
    fromNodeId: string;
    toNodeId: string;
    conditionType: string;
  }>;
}

/**
 * Serializes a WorkflowGraph into the exact SaveDraftHttpRequest wire shape.
 *
 * Steps:
 * 1. Copy startNodeId verbatim.
 * 2. Map each GraphNode to its wire DTO - properties is already a plain string dictionary, so it
 *    carries over unchanged (this is exactly how an authoring-time iteration cap, stored under
 *    MAX_ITERATIONS_PROPERTY_KEY in a node's properties, survives the real wire shape - Architect
 *    decision (2)).
 * 3. Map each GraphEdge to its wire DTO - conditionType is sent as its literal string name
 *    ("Always"/"OnSuccess"/"OnFailure"), matching the real GraphEdgeHttpDto's
 *    [JsonConverter(typeof(JsonStringEnumConverter))] exactly.
 */
export function toSaveDraftHttpRequest(graph: WorkflowGraph, authorId: string): SaveDraftHttpRequestJson {
  return {
    authorId,
    startNodeId: graph.startNodeId,
    nodes: graph.nodes.map((node) => ({
      nodeId: node.nodeId,
      nodeType: node.nodeType,
      displayName: node.displayName,
      properties: { ...node.properties },
    })),
    edges: graph.edges.map((edge) => ({
      edgeId: edge.edgeId,
      fromNodeId: edge.fromNodeId,
      toNodeId: edge.toNodeId,
      conditionType: edge.conditionType,
    })),
  };
}

/**
 * Parses the wire shape back into a WorkflowGraph - the inverse of {@link toSaveDraftHttpRequest},
 * used by serializationRoundTrip.test.ts to prove nothing the validator relies on is lost crossing
 * the real wire boundary, and by the Registry's own GET .../promoted response shape (which carries
 * the same node/edge field names) when Studio later reads a promoted graph back.
 *
 * Steps:
 * 1. Validate conditionType is one of the three real values - a payload from an untrusted/stale
 *    source could carry anything; reject rather than silently coercing.
 * 2. Rebuild the WorkflowGraph with the same field names, so a round trip is lossless for every
 *    field the real DTO itself carries.
 */
export function fromSaveDraftHttpRequest(json: SaveDraftHttpRequestJson): WorkflowGraph {
  return fromGraphDocumentJson(json);
}

/** The wire shape `GET /api/v1/workflows/{id}/versions/draft` and `/promoted` return - identical
 * to {@link SaveDraftHttpRequestJson} minus `authorId` (a request-only field, never part of a
 * stored/returned graph document). Added 2026-10-30 (Workflow Studio UX pass) so Studio can load
 * a previously-saved draft back into the canvas - see workflowDefinitionClient.ts's own header for
 * why this previously had no caller at all. */
export interface GraphDocumentHttpResponseJson {
  startNodeId: string;
  nodes: SaveDraftHttpRequestJson['nodes'];
  edges: SaveDraftHttpRequestJson['edges'];
}

/** Parses a `GraphDocumentHttpResponseJson` (no `authorId`) into a `WorkflowGraph` - the shared
 * core {@link fromSaveDraftHttpRequest} also delegates to, since both wire shapes carry identical
 * node/edge fields. */
export function fromGraphDocumentJson(json: GraphDocumentHttpResponseJson): WorkflowGraph {
  return {
    startNodeId: json.startNodeId,
    nodes: json.nodes.map((n) => ({
      nodeId: n.nodeId,
      nodeType: n.nodeType,
      displayName: n.displayName,
      properties: { ...n.properties },
    })),
    edges: json.edges.map((e) => {
      if (e.conditionType !== 'Always' && e.conditionType !== 'OnSuccess' && e.conditionType !== 'OnFailure') {
        throw new Error(`Unknown conditionType "${e.conditionType}" on edge "${e.edgeId}".`);
      }
      return {
        edgeId: e.edgeId,
        fromNodeId: e.fromNodeId,
        toNodeId: e.toNodeId,
        conditionType: e.conditionType,
      };
    }),
  };
}
