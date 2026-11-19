// File: agentContracts.ts
// Typed-binding knowledge for Studio (build-agent-contracts, ADR 0002): what the output of an agent.invoke or data.transform
// node looks like, as a JSON Schema, so the binding picker can offer real fields, the validator can compare types, and the
// agent.invoke editor can draw one row per input property. Pure functions over the graph and the pinned versions' schemas
// (NodeValidationContext.agentContracts); nothing here does I/O.
//
// WHAT IS KNOWN: the envelope fields of an agent.invoke (status, summary, artifacts[n].ref, confidence ...) and `result.*`
// from the pinned version's output schema (or { text } when it has none), and a data.transform that declares OutputSchemaJson.
// Everything else (workflow input, assets, loop items, other node types, a contract not loaded yet) is UNKNOWN and is always
// accepted, exactly as the server's promotion check treats it.

import { AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY } from '../nodeTypes/agentInvokeNodeType';
import { DATA_TRANSFORM_TYPE_ID, TRANSFORM_OUTPUT_SCHEMA_KEY } from '../nodeTypes/dataTransformNodeType';
import type { AgentContract } from '../nodeTypes/INodeTypeDefinition';
import type { GraphNode, WorkflowGraph } from '../types';
import type { BindingReference } from './bindingSyntax';
import { listSchemaPaths, objectViewOf, parseSchemaText, typeAtPath, typeOf, type SchemaNode, type SchemaPath, type SchemaType } from './schemaPaths';

/** The pinned versions' contracts, keyed by lower-case agentVersionId. */
export type AgentContracts = ReadonlyMap<string, AgentContract>;

/** The envelope's `status` values. */
export const ENVELOPE_STATUSES = ['succeeded', 'needs_review', 'failed'] as const;

/** The result of a schema-less agent: { text }. */
const SCHEMA_LESS_RESULT: SchemaNode = { type: 'object', properties: { text: { type: 'string' } }, required: ['text'] };

/**
 * Builds the JSON Schema of an agent.invoke node's whole output.
 * @param resultSchema The pinned version's output schema (the shape of `result`), or null for a schema-less agent.
 * @returns An object schema with status, result, summary, artifacts, evidence, issues, confidence, turnText and, for a schema-less agent, text.
 */
export function envelopeSchema(resultSchema: SchemaNode | null): SchemaNode {
  const properties: Record<string, unknown> = {
    status: { type: 'string', enum: [...ENVELOPE_STATUSES] },
    result: resultSchema ?? SCHEMA_LESS_RESULT,
    summary: { type: 'string' },
    artifacts: { type: 'array', items: { type: 'object', properties: { name: { type: 'string' }, ref: { type: 'string' }, rows: { type: 'integer' }, format: { type: 'string' } } } },
    evidence: { type: 'array', items: { type: 'object', properties: { kind: { type: 'string' }, ref: { type: 'string' }, note: { type: 'string' } } } },
    issues: { type: 'array', items: { type: 'object', properties: { code: { type: 'string' }, message: { type: 'string' }, field: { type: 'string' } } } },
    confidence: { type: 'number' },
    turnText: { type: 'string' },
  };
  if (resultSchema === null) properties['text'] = { type: 'string' };
  return { type: 'object', required: ['status', 'result'], properties };
}

/**
 * Finds the contract of an agent.invoke node's pinned version.
 * @param node The node.
 * @param contracts The known contracts.
 * @returns The contract, or undefined when the node is not an agent step, is not pinned, or the version has not been loaded.
 */
export function contractOf(node: GraphNode, contracts: AgentContracts | undefined): AgentContract | undefined {
  if (node.nodeType !== AGENT_INVOKE_TYPE_ID) return undefined;
  const id = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
  return id === '' ? undefined : contracts?.get(id);
}

/**
 * The schema of a node's whole output, when Studio knows it.
 * @param node The producing node.
 * @param contracts The known contracts.
 * @returns For agent.invoke with a known contract, the envelope with `result` from its output schema (a schema that does not parse counts as unknown); for data.transform with a usable OutputSchemaJson, that schema; otherwise undefined.
 */
export function outputSchemaOf(node: GraphNode, contracts: AgentContracts | undefined): SchemaNode | undefined {
  if (node.nodeType === AGENT_INVOKE_TYPE_ID) {
    const contract = contractOf(node, contracts);
    if (!contract) return undefined;
    const parsed = parseSchemaText(contract.outputSchemaJson);
    return parsed.ok ? envelopeSchema(parsed.schema) : undefined;
  }
  if (node.nodeType === DATA_TRANSFORM_TYPE_ID) {
    const parsed = parseSchemaText(node.properties[TRANSFORM_OUTPUT_SCHEMA_KEY]);
    return parsed.ok && parsed.schema ? parsed.schema : undefined;
  }
  return undefined;
}

/**
 * Lists the typed paths the binding picker offers for one node's output.
 * @param node The producing node.
 * @param contracts The known contracts.
 * @returns Paths relative to `output.` (for example `status`, `result.total`, `artifacts[0].ref`), or undefined when the shape is not known (the picker then falls back to the node type's documented fields).
 * @remarks
 * Steps:
 * 1. Take the output schema (envelope or declared transform schema); none means unknown.
 * 2. List its paths. For an agent step drop the internal `turnText` and the evidence and issues detail, which are rarely bound; keep status, summary, confidence, artifacts and everything under result.
 * 3. A schema-less agent therefore offers its `text` and the envelope fields only.
 */
export function listOutputPaths(node: GraphNode, contracts: AgentContracts | undefined): SchemaPath[] | undefined {
  const schema = outputSchemaOf(node, contracts);
  if (!schema) return undefined;
  const all = listSchemaPaths(schema);
  if (node.nodeType !== AGENT_INVOKE_TYPE_ID) return all;
  return all.filter((p) => p.path !== 'turnText' && !/^(evidence|issues)\[0\]/.test(p.path));
}

/**
 * The type of a binding's source, when it can be known.
 * @param graph The graph.
 * @param reference A parsed reference.
 * @param contracts The known contracts.
 * @returns The type at the referenced path, or undefined when unknown: a non-node source, a node of another type, a contract not loaded, or a path the schema does not describe.
 */
export function sourceTypeOf(graph: WorkflowGraph, reference: BindingReference, contracts: AgentContracts | undefined): SchemaType | undefined {
  if (reference.root !== 'node') return undefined;
  const target = graph.nodes.find((n) => n.nodeId === reference.id);
  if (!target) return undefined;
  const schema = outputSchemaOf(target, contracts);
  if (!schema) return undefined;
  if (reference.steps.length === 0) return 'object';
  return typeAtPath(schema, reference.steps);
}

/** One input property of an agent version, as the typed input editor draws it. */
export interface InputProperty {
  readonly name: string;
  readonly type: SchemaType | undefined;
  readonly required: boolean;
  readonly description: string;
  readonly enumValues?: readonly unknown[];
}

/**
 * Lists the top-level properties of an input schema.
 * @param inputSchemaJson The version's input schema text, or null.
 * @returns The properties (empty list when the schema has none), or null when the version has no usable input schema (so the node keeps TaskInput).
 */
export function inputPropertiesOf(inputSchemaJson: string | null | undefined): InputProperty[] | null {
  const parsed = parseSchemaText(inputSchemaJson);
  if (!parsed.ok || !parsed.schema) return null;
  const root = parsed.schema;
  const view = objectViewOf(root, root);
  if (!view) return [];
  return [...view.properties].map(([name, child]) => {
    const enumValues = Array.isArray(child['enum']) ? (child['enum'] as unknown[]) : undefined;
    return {
      name,
      type: typeOf(root, child),
      required: view.required.has(name),
      description: typeof child['description'] === 'string' ? child['description'] : '',
      ...(enumValues ? { enumValues } : {}),
    };
  });
}
