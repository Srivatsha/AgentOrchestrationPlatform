// File: validateBindings.ts
// Graph-level validation of data-flow bindings, run by GraphValidator after the per-node checks.
// It catches at authoring time what the Agent Runner would otherwise fail on at run time:
//   BINDING_SYNTAX              the value does not parse (bindings are references, not expressions)
//   BINDING_UNKNOWN_NODE        names a node that is not in the graph
//   BINDING_NODE_NOT_UPSTREAM   names a node that cannot reach this one (so cannot have run first)
//   BINDING_SELF_REFERENCE      a node reading its own output
//   BINDING_UNKNOWN_FIELD       names an output field the producer's type does not document
//   BINDING_ITEM_OUTSIDE_LOOP   item/index/count outside a for-each body
//   BINDING_DECISION_FIELD_SHAPE a decision Field mixing a binding with other text
//   BINDING_NOT_SUPPORTED       (warning) braces in a property the runner does not resolve; the text
//                               stays literal. A warning, not blocking, so existing workflows whose
//                               prompts happen to contain mustache text stay publishable.
// Asset existence/type is checked where the asset list is known (the property editor), since the
// graph validator has no project context.

import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import { checkReference } from './bindingScope';
import { containsBinding, isSingleReference, parseBindingTemplate } from './bindingSyntax';

/** The binding problems of ONE node (used by the graph validator and by the property editor for the selected node). */
export function validateNodeBindings(graph: WorkflowGraph, registry: NodeTypeRegistry, node: GraphNode): ValidationIssue[] {
  const issues: ValidationIssue[] = [];
  const definition = registry.get(node.nodeType);
  const schema = definition?.getPropertySchema() ?? {};

  for (const [key, value] of Object.entries(node.properties)) {
    if (!containsBinding(value)) continue;

    const property = schema[key];
    const title = property?.title ?? key;

    if (!property?.bindable) {
      issues.push({
        severity: 'warning',
        code: 'BINDING_NOT_SUPPORTED',
        message: `Node "${node.nodeId}" property "${title}" contains braces, but this property does not support bindings, so the text is used as written. Write \\{{ to silence this.`,
        nodeId: node.nodeId,
      });
      continue;
    }

    const parsed = parseBindingTemplate(value);
    if (!parsed.ok) {
      issues.push({ severity: 'blocking', code: 'BINDING_SYNTAX', message: `Node "${node.nodeId}" property "${title}": ${parsed.error}`, nodeId: node.nodeId });
      continue;
    }

    if (node.nodeType === 'decision' && key === 'Field' && !isSingleReference(value)) {
      issues.push({
        severity: 'blocking',
        code: 'BINDING_DECISION_FIELD_SHAPE',
        message: `Decision "${node.nodeId}": a bound Field must be exactly one binding with no other text, for example {{nodes.score.output.n}}.`,
        nodeId: node.nodeId,
      });
    }

    for (const segment of parsed.segments) {
      if (!('reference' in segment)) continue;
      const problem = checkReference(graph, registry, node, segment.reference);
      if (problem) issues.push({ severity: 'blocking', code: problem.code, message: problem.message, nodeId: node.nodeId });
    }
  }

  return issues;
}

/** Binding problems for the whole graph, in node declaration order. */
export function validateGraphBindings(graph: WorkflowGraph, registry: NodeTypeRegistry): ValidationIssue[] {
  return graph.nodes.flatMap((node) => validateNodeBindings(graph, registry, node));
}
