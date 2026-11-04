// File: mockBindings.ts
// What a binding looks like in a DRY RUN. The simulator never calls real connectors, so it has no real
// values; instead of pretending, it shows each bound property with every reference replaced by a clearly
// labelled placeholder (<mock:nodes.fetch.output.body>) and flags any reference the runner would reject.
// SimulationPanel prints these with a "mocked" label so nobody mistakes them for real data.

import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../types';
import { checkReference } from './bindingScope';
import { containsBinding, parseBindingTemplate } from './bindingSyntax';

/** One bound property as the dry run sees it. */
export interface SimulatedBinding {
  readonly property: string;
  /** The property text as authored. */
  readonly template: string;
  /** The text with every reference replaced by a mock placeholder; null when unresolved. */
  readonly mockedValue: string | null;
  /** 'mocked' = would resolve at runtime (value is a placeholder); 'unresolved' = the runner would fail this node. */
  readonly status: 'mocked' | 'unresolved';
  /** Why it is unresolved. */
  readonly problem?: string;
}

/** Builds the dry-run view of a node's bindable properties (empty when it has no bindings). */
export function simulateBindings(graph: WorkflowGraph, registry: NodeTypeRegistry, node: GraphNode): SimulatedBinding[] {
  const schema = registry.get(node.nodeType)?.getPropertySchema() ?? {};
  const out: SimulatedBinding[] = [];

  for (const [property, template] of Object.entries(node.properties)) {
    if (!schema[property]?.bindable || !containsBinding(template)) continue;

    const parsed = parseBindingTemplate(template);
    if (!parsed.ok) {
      out.push({ property, template, mockedValue: null, status: 'unresolved', problem: parsed.error });
      continue;
    }

    let problem: string | undefined;
    let mocked = '';
    for (const segment of parsed.segments) {
      if ('literal' in segment) {
        mocked += segment.literal;
        continue;
      }
      problem ??= checkReference(graph, registry, node, segment.reference)?.message;
      mocked += `<mock:${segment.reference.text}>`;
    }

    out.push(problem ? { property, template, mockedValue: null, status: 'unresolved', problem } : { property, template, mockedValue: mocked, status: 'mocked' });
  }

  return out;
}
