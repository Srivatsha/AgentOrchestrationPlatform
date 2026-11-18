// File: types.ts
// The framework-agnostic graph document model this entire chunk is built around -- deliberately
// mirroring the REAL wire shape of SaveDraftHttpRequest
// (src/WorkflowRegistry/AgentPlatform.WorkflowRegistry.Api/Contracts/SaveDraftHttpRequest.cs) field-for-field
// (nodeId/nodeType/displayName/properties, edgeId/fromNodeId/toNodeId/conditionType,
// startNodeId), not an independently-invented shape that would need a lossy translation layer at
// publish time. Kept in its own file (rather than folded into the validator or the canvas state
// module) because every other domain module -- node type registry, validator, simulator,
// serializer, and every React component -- imports these same types; a shared leaf module with no
// dependencies of its own avoids a circular-import risk across those five areas.

/**
 * The three edge conditions the real Agent Runner interprets (see
 * AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType, serialized with
 * JsonStringEnumConverter so the wire value is the literal enum member name). "Always" fires
 * unconditionally; "OnSuccess"/"OnFailure" fire based on the upstream node's own outcome (a
 * decision node's match result, or a toolkit/harness node's success/failure).
 */
export type EdgeConditionType = 'Always' | 'OnSuccess' | 'OnFailure';

/** One node in the graph document -- field names match GraphNodeHttpDto exactly. */
export interface GraphNode {
  readonly nodeId: string;
  readonly nodeType: string;
  readonly displayName?: string;
  /**
   * Free-form string configuration. This is also where an authoring-time iteration cap lives
   * (well-known key {@link MAX_ITERATIONS_PROPERTY_KEY}) -- see validation/cycleExitRule.ts's own
   * header for why: GraphEdge carries no property bag on the real wire shape, so an edge-level cap
   * would be silently dropped on save (Architect decision (2) of this chunk's dispatch brief).
   */
  readonly properties: Readonly<Record<string, string>>;
}

/** One edge in the graph document -- field names match GraphEdgeHttpDto exactly. */
export interface GraphEdge {
  readonly edgeId: string;
  readonly fromNodeId: string;
  readonly toNodeId: string;
  readonly conditionType: EdgeConditionType;
}

/** The full graph document Studio authors and the one WorkflowRegistry.SaveDraftAsync ultimately persists. */
export interface WorkflowGraph {
  readonly startNodeId: string;
  readonly nodes: readonly GraphNode[];
  readonly edges: readonly GraphEdge[];
}

/** Severity of a single validation finding -- "blocking" disables Publish; "warning" never does. */
export type ValidationSeverity = 'blocking' | 'warning';

/**
 * One structural or node-level finding from {@link IGraphValidator} or
 * {@link INodeTypeDefinition.validate}. Always data, never a thrown exception -- per
 * component-technical-specification.md §2's own contract comment on
 * INodeTypeDefinition.validate ("never throw; validation issues are data, not exceptions").
 */
export interface ValidationIssue {
  readonly severity: ValidationSeverity;
  /** A stable, machine-checkable code (e.g. "CYCLE_NO_EXIT") -- what golden-file tests assert on, never the free-text message. */
  readonly code: string;
  /** Human-readable explanation shown in the ValidationPanel. */
  readonly message: string;
  /** The node this finding is about, if any. */
  readonly nodeId?: string;
  /** The edge this finding is about, if any. */
  readonly edgeId?: string;
}

/**
 * The well-known node property key an authoring-time iteration cap is stored under, on the
 * loop-head node (the cycle member whose own repeated execution the cap is meant to bound) --
 * Architect decision (2): this is a plain string entry in GraphNode.properties, so it survives
 * SaveDraftHttpRequest's real wire shape verbatim; an edge-level field would not.
 */
export const MAX_ITERATIONS_PROPERTY_KEY = 'MaxIterations';

/**
 * Reads and parses a node's declared iteration cap, if any.
 *
 * Steps:
 * 1. Look up {@link MAX_ITERATIONS_PROPERTY_KEY} in the node's properties bag.
 * 2. Parse it as a positive integer; a missing, non-numeric, or non-positive value is treated as
 *    "no cap declared" rather than a parse error -- the validator must never throw on a malformed
 *    property, only report a ValidationIssue.
 */
export function getDeclaredIterationCap(node: GraphNode): number | null {
  const raw = node.properties[MAX_ITERATIONS_PROPERTY_KEY];
  if (raw === undefined) {
    return null;
  }
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
}
