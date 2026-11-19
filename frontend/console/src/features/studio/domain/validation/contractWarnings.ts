// File: contractWarnings.ts
// The two client-side WARNINGS that come with typed agent contracts (build-agent-contracts, ADR 0002). Both are non-blocking,
// like the other warnings in the validation panel; the server's promotion check (AGENT_INPUT_MISMATCH) is the authority.
//
//   BINDING_TYPE_MISMATCH         an agent step's input field is bound to a value whose type Studio KNOWS and that cannot fit the
//                                 input schema's type for that field (integer and number fit each other). A source or target whose
//                                 type is unknown (workflow input, assets, a contract not loaded yet) is never reported.
//   AGENT_NEEDS_REVIEW_UNHANDLED  an agent step that can finish with status needs_review, with no Decision after it that tests
//                                 {{nodes.<id>.output.status}}. There is NO automatic routing: the author wires it (owner decision).
//
// Only an agent whose version is KNOWN to declare an output schema can finish needing review (it answers in the envelope and
// chooses the status). An agent without one answers { text } with status succeeded, and an agent whose contract is not loaded
// yet is unknown: neither is warned about, so a workflow is never nagged on a guess.

import { contractOf, inputPropertiesOf, sourceTypeOf, type AgentContracts } from '../dataMapping/agentContracts';
import { findBindingReferences, isSingleReference, parseBindingTemplate } from '../dataMapping/bindingSyntax';
import { leafText } from '../dataMapping/transformMapping';
import { typesCompatible, type SchemaType } from '../dataMapping/schemaPaths';
import { AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY, INPUT_BINDINGS_KEY } from '../nodeTypes/agentInvokeNodeType';
import { DECISION_TYPE_ID } from '../nodeTypes/decisionNodeType';
import { canReach } from '../nodeTypes/graphQueries';
import type { ValidationIssue, WorkflowGraph } from '../types';

/** The JSON type of a literal value in InputBindings (a string that is not a single binding is text). */
function literalType(value: unknown): SchemaType | undefined {
  if (typeof value === 'number') return Number.isInteger(value) ? 'integer' : 'number';
  if (typeof value === 'boolean') return 'boolean';
  if (Array.isArray(value)) return 'array';
  if (typeof value === 'object' && value !== null) return 'object';
  return undefined;
}

/**
 * Warns about InputBindings values whose known type cannot fit the input schema.
 * @param graph The graph.
 * @param contracts The known contracts.
 * @returns One BINDING_TYPE_MISMATCH warning per mismatched input field.
 * @remarks
 * Steps:
 * 1. For each agent step whose pinned version has an input schema and whose InputBindings is a JSON object, read the declared properties.
 * 2. For each bound field the schema declares: a leaf that is exactly one binding takes the source's type (unknown means skip); a leaf that is other text is a string; a number, boolean, list or object literal has its own type; null is skipped.
 * 3. Report when the source type is known and does not fit the field's type.
 */
export function typeMismatchWarnings(graph: WorkflowGraph, contracts: AgentContracts | undefined): ValidationIssue[] {
  const issues: ValidationIssue[] = [];
  for (const node of graph.nodes) {
    const contract = contractOf(node, contracts);
    const properties = inputPropertiesOf(contract?.inputSchemaJson);
    const text = node.properties[INPUT_BINDINGS_KEY];
    if (!contract || !properties || !text || text.trim() === '') continue;
    let bound: unknown;
    try {
      bound = JSON.parse(text);
    } catch {
      continue;
    }
    if (typeof bound !== 'object' || bound === null || Array.isArray(bound)) continue;
    for (const [field, value] of Object.entries(bound)) {
      const target = properties.find((p) => p.name === field);
      if (!target?.type) continue;
      const leaf = leafText(value);
      let source: SchemaType | undefined;
      let shown: string;
      if (leaf) {
        if (isSingleReference(leaf.text)) {
          const parsed = parseBindingTemplate(leaf.text.trim());
          const reference = parsed.ok && 'reference' in parsed.segments[0] ? parsed.segments[0].reference : undefined;
          source = reference ? sourceTypeOf(graph, reference, contracts) : undefined;
          shown = leaf.text.trim();
        } else {
          source = 'string';
          shown = `"${leaf.text}"`;
        }
      } else {
        source = literalType(value);
        shown = JSON.stringify(value);
      }
      if (!typesCompatible(source, target.type)) {
        issues.push({
          severity: 'warning',
          code: 'BINDING_TYPE_MISMATCH',
          message: `Agent node "${node.nodeId}" input "${field}" expects ${target.type}, but ${shown} is ${source}. The step would fail its input check.`,
          nodeId: node.nodeId,
        });
      }
    }
  }
  return issues;
}

/**
 * Warns about agent steps whose needs_review outcome nothing handles.
 * @param graph The graph.
 * @param contracts The known contracts.
 * @returns One AGENT_NEEDS_REVIEW_UNHANDLED warning per agent step with no Decision after it testing its status.
 * @remarks
 * Steps:
 * 1. Consider each agent step that has a pinned version whose output schema is known; skip the rest (no schema, or not loaded).
 * 2. Look for a Decision that the step can reach and whose property values contain a binding to this step's `output.status`.
 * 3. None found: warn, naming the step and the binding to test. Nothing is routed automatically.
 */
export function needsReviewWarnings(graph: WorkflowGraph, contracts: AgentContracts | undefined): ValidationIssue[] {
  const issues: ValidationIssue[] = [];
  for (const node of graph.nodes) {
    if (node.nodeType !== AGENT_INVOKE_TYPE_ID) continue;
    if ((node.properties[AGENT_VERSION_ID_KEY] ?? '').trim() === '') continue;
    const contract = contractOf(node, contracts);
    if (!contract || (contract.outputSchemaJson ?? '').trim() === '') continue;
    const handled = graph.nodes.some(
      (d) =>
        d.nodeType === DECISION_TYPE_ID &&
        canReach(graph, node.nodeId, d.nodeId) &&
        Object.values(d.properties).some((value) =>
          findBindingReferences(value).some((r) => r.root === 'node' && r.id === node.nodeId && r.steps.length > 0 && 'name' in r.steps[0] && r.steps[0].name.toLowerCase() === 'status'),
        ),
    );
    if (!handled) {
      issues.push({
        severity: 'warning',
        code: 'AGENT_NEEDS_REVIEW_UNHANDLED',
        message: `needs_review is not handled: agent node "${node.nodeId}" can finish needing review, and no Decision after it tests {{nodes.${node.nodeId}.output.status}}. Add a Decision on that field to route it; nothing is routed automatically.`,
        nodeId: node.nodeId,
      });
    }
  }
  return issues;
}

/**
 * All contract warnings for a graph.
 * @param graph The graph.
 * @param contracts The known contracts.
 * @returns The type-mismatch warnings followed by the needs_review warnings.
 */
export function contractWarnings(graph: WorkflowGraph, contracts: AgentContracts | undefined): ValidationIssue[] {
  return [...typeMismatchWarnings(graph, contracts), ...needsReviewWarnings(graph, contracts)];
}
