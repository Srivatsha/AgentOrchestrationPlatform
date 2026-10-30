// File: INodeTypeDefinition.ts
// The TypeScript realization of component-technical-specification.md §2's INodeTypeDefinition
// contract, verbatim in shape (typeId/category/getPropertySchema/validate) -- kept in its own file
// because it is the OCP seam the spec calls out explicitly ("new node types... are added by
// registering an INodeTypeDefinition... without modifying the canvas engine"): the canvas,
// property editor, and validator all depend on this interface alone, never on a concrete node
// type's class.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';

/**
 * A minimal JSON-Schema-shaped description of a node's property form -- enough structure for
 * PropertyEditor to render real inputs (string/number/enum) and for a node type's own validate()
 * to check required/enum constraints, without pulling in a full JSON Schema validator library for
 * what is, in this graph model, always a flat string-keyed property bag.
 */
export interface JsonSchemaProperty {
  readonly type: 'string' | 'number' | 'enum';
  readonly title: string;
  readonly required?: boolean;
  readonly default?: string;
  /** Only present when type is "enum" -- the allowed values, e.g. populated from the real connector catalog for toolkit.http's ConnectorType field. */
  readonly enumValues?: readonly string[];
  /** Short help text shown under the field in PropertyEditor. */
  readonly description?: string;
}

/** A node type's full property schema: one entry per property key. */
export type JsonSchema = Readonly<Record<string, JsonSchemaProperty>>;

/** The four node categories the canvas renders with a distinct shape/color -- see NodeShape.tsx. */
export type NodeCategory = 'action' | 'decision' | 'human' | 'control';

/**
 * Describes one node type available on the canvas palette -- implemented once per node type and
 * registered at startup via {@link buildNodeTypeRegistry}. Mirrors
 * component-technical-specification.md §2's INodeTypeDefinition exactly.
 */
export interface INodeTypeDefinition {
  /** e.g. "toolkit.http" -- matches the real NodeType string the Agent Runner's own INodeExecutor.CanHandle checks (see ToolkitActionNodeExecutor.NodeType), never a Studio-invented name. */
  readonly typeId: string;
  readonly category: NodeCategory;
  /** Shown in the palette and as the node's default label. */
  readonly displayName: string;
  /** Short sub-label the canvas renders under the node's title (e.g. "HITL wait — pauses the run" for approval.human), per this chunk's own AX requirement to match atlas §02's visual language. */
  readonly subLabel?: string;

  /** JSON Schema used to render and validate the node's property editor. */
  getPropertySchema(): JsonSchema;

  /**
   * Validates one node instance beyond generic schema validation.
   *
   * Steps:
   * 1. Validate the node's properties against getPropertySchema() (required fields present,
   *    enum values within the allowed set).
   * 2. Run any type-specific structural rule (e.g. a terminal node must have zero outgoing
   *    edges).
   * 3. Return a list of ValidationIssue, empty if the node is valid -- never throw.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[];
}
