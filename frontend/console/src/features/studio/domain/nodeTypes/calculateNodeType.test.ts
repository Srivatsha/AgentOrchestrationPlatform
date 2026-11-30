// File: calculateNodeType.test.ts
// Tests for the Calculate node type and the Decision compare-with option in Studio draft validation (build-calculate-step): Values is required, every line is parsed with the
// engine and a bad line is reported with its line number (syntax, unknown name or function, duplicate name), runtime-only problems are not static errors, the output names
// and types come from the parsed lines so later steps can bind to them (and an unknown output name is refused like any other binding), and a Decision with CompareWithBinding
// does not need an Expected value (and must hold exactly one binding) while an old decision with a fixed value validates exactly as before.

import { describe, expect, it } from 'vitest';
import { formatDecisionRule } from '../../components/Canvas/ruleText';
import { GraphValidator } from '../validation/GraphValidator';
import type { GraphNode, WorkflowGraph } from '../types';
import { calculateNodeType } from './calculateNodeType';
import { decisionNodeType } from './decisionNodeType';
import { buildNodeTypeRegistry } from './registry';

const registry = buildNodeTypeRegistry(['HttpApi']);

/** A calculate node with the given Values. */
function calc(values: string | undefined): GraphNode {
  return { nodeId: 'calc', nodeType: 'transform.calculate', properties: values === undefined ? {} : { Values: values } };
}

/** A graph: start -> calc -> decision -> end with the given decision properties. */
function graphWith(values: string, decisionProps: Record<string, string>): WorkflowGraph {
  return {
    startNodeId: 'start',
    nodes: [
      { nodeId: 'start', nodeType: 'transform.set', properties: { Fields: 'unitPrice = 5' } },
      calc(values),
      { nodeId: 'check', nodeType: 'decision', properties: { Field: '{{nodes.calc.output.variance}}', Operator: 'GreaterThan', ...decisionProps } },
      { nodeId: 'end', nodeType: 'terminal', properties: {} },
    ],
    edges: [
      { edgeId: 'e1', fromNodeId: 'start', toNodeId: 'calc', conditionType: 'Always' },
      { edgeId: 'e2', fromNodeId: 'calc', toNodeId: 'check', conditionType: 'Always' },
      { edgeId: 'e3', fromNodeId: 'check', toNodeId: 'end', conditionType: 'OnSuccess' },
    ],
  };
}

describe('calculateNodeType', () => {
  it('is the Calculate action in the Flow control group with one required, bindable input property', () => {
    expect(calculateNodeType).toMatchObject({ typeId: 'transform.calculate', displayName: 'Calculate', category: 'action', paletteGroup: 'Flow control' });
    expect(calculateNodeType.getPropertySchema().Values).toMatchObject({ required: true, bindable: true, role: 'input', type: 'string' });
    expect(registry.get('transform.calculate')).toBe(calculateNodeType);
  });

  it('requires Values', () => {
    const issues = calculateNodeType.validate(calc(undefined), { startNodeId: 'calc', nodes: [], edges: [] });
    expect(issues.map((i) => i.code)).toEqual(['MISSING_REQUIRED_PROPERTY']);
  });

  it('accepts valid lines, including aliases, and does not report runtime-only problems', () => {
    const text = 'a = 1 + 2\nb = Math.Round(a / 3, 2)\nc = IF(b > 0, "pos", "neg")\nd = 1 / 0\ne = "a" + 1';
    expect(calculateNodeType.validate(calc(text), { startNodeId: 'calc', nodes: [], edges: [] })).toEqual([]);
  });

  it('reports every bad line with its line number, unknown names and functions included', () => {
    const text = 'a = 1 +\nb = nosuch(1)\nc = zz + 1\nd = 2\nd = 3';
    const issues = calculateNodeType.validate(calc(text), { startNodeId: 'calc', nodes: [], edges: [] });
    expect(issues.every((i) => i.severity === 'blocking' && i.code === 'CALCULATE_EXPRESSION_INVALID' && i.nodeId === 'calc')).toBe(true);
    expect(issues).toHaveLength(4);
    expect(issues[0]!.message).toContain('Line 1:');
    expect(issues[1]!.message).toContain("Line 2: unknown function 'nosuch'");
    expect(issues[2]!.message).toContain("Line 3: unknown name 'zz'");
    expect(issues[3]!.message).toContain("Line 5: 'd' is already defined");
  });

  it('reports more than 64 different references on the first line that goes over, with its line number', () => {
    const lines: string[] = [];
    for (let i = 1; i <= 32; i++) lines.push(`v${i} = {{a${i}}} + {{b${i}}}`);
    lines.push('over = {{a1}} + {{extra}}');
    lines.push('fine = 1');
    const issues = calculateNodeType.validate(calc(lines.join(String.fromCharCode(10))), { startNodeId: 'calc', nodes: [], edges: [] });
    expect(issues).toHaveLength(1);
    expect(issues[0]!.code).toBe('CALCULATE_EXPRESSION_INVALID');
    expect(issues[0]!.message).toContain('Line 33: this step uses more than 64 different values from the run.');
  });

  it('describes its output from the parsed lines, with types, so later steps can pick the names', () => {
    const node = calc('variance = 5 - 3\nok = variance > 1\nlabel = "x"\nbad = 1 +');
    expect(calculateNodeType.getOutputSchema!(node)).toEqual({
      variance: { type: 'number', title: 'variance', role: 'output' },
      ok: { type: 'boolean', title: 'ok', role: 'output' },
      label: { type: 'string', title: 'label', role: 'output' },
      bad: { type: 'string', title: 'bad', role: 'output' },
    });
  });

  it('lets a later step bind to a named value and refuses a name the lines do not produce', () => {
    const good = new GraphValidator(registry).validate(graphWith('variance = 5 - 3', { ExpectedValue: '1' }));
    expect(good.filter((i) => i.severity === 'blocking')).toEqual([]);
    const unknown = new GraphValidator(registry).validate(graphWith('other = 5 - 3', { ExpectedValue: '1' }));
    expect(unknown.map((i) => i.code)).toContain('BINDING_UNKNOWN_FIELD');
  });
});

describe('decision compare-with', () => {
  const run = (props: Record<string, string>) => decisionNodeType.validate({ nodeId: 'check', nodeType: 'decision', properties: { Field: 'score', Operator: 'Equals', ...props } }, { startNodeId: 'check', nodes: [], edges: [{ edgeId: 'e', fromNodeId: 'check', toNodeId: 'x', conditionType: 'Always' }] });

  it('still requires a fixed Expected value when there is no compare-with binding (existing decisions unchanged)', () => {
    expect(run({}).map((i) => i.code)).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(run({ ExpectedValue: '80' })).toEqual([]);
  });

  it('does not require Expected value when CompareWithBinding is set to one binding', () => {
    expect(run({ CompareWithBinding: '{{nodes.calc.output.tolerance}}' })).toEqual([]);
  });

  it('lets CompareWithBinding win when both fields are set: the fixed value is ignored, never required or checked', () => {
    expect(run({ ExpectedValue: '80', CompareWithBinding: '{{nodes.calc.output.tolerance}}' })).toEqual([]);
    expect(run({ ExpectedValue: '', CompareWithBinding: '{{nodes.calc.output.tolerance}}' })).toEqual([]);
    // The binding is still checked, and a good fixed value does not rescue a bad binding.
    expect(run({ ExpectedValue: '80', CompareWithBinding: 'x {{nodes.calc.output.t}}' }).map((i) => i.code)).toEqual(['DECISION_COMPARE_WITH_INVALID']);
    // The canvas rule reads the binding too, not the fixed value.
    expect(formatDecisionRule({ Field: 'score', Operator: 'Equals', ExpectedValue: '80', CompareWithBinding: '{{nodes.calc.output.tolerance}}' }).text).toContain('tolerance');
  });

  it('refuses a compare-with that is not exactly one binding', () => {
    expect(run({ CompareWithBinding: '5' }).map((i) => i.code)).toEqual(['DECISION_COMPARE_WITH_INVALID']);
    expect(run({ CompareWithBinding: 'x {{nodes.calc.output.t}}' }).map((i) => i.code)).toEqual(['DECISION_COMPARE_WITH_INVALID']);
  });

  it('offers CompareWithBinding as an optional bindable input, and ExpectedValue as optional', () => {
    const schema = decisionNodeType.getPropertySchema();
    expect(schema.CompareWithBinding).toMatchObject({ bindable: true, role: 'input' });
    expect(schema.CompareWithBinding!.required).toBeFalsy();
    expect(schema.ExpectedValue!.required).toBeFalsy();
  });

  it('shows the binding form sensibly on the diamond: the value name on the diamond, the whole binding in the tooltip', () => {
    const rule = formatDecisionRule({ Field: 'variance', Operator: 'LessThanOrEqual', CompareWithBinding: '{{nodes.calc.output.tol}}' });
    expect(rule.configured).toBe(true);
    expect(rule.text).toBe('variance ≤ tol?');
    expect(rule.full).toBe('variance ≤ {{nodes.calc.output.tol}}?');
    expect(formatDecisionRule({ Field: 'score', Operator: 'Equals', ExpectedValue: '95' }).text).toBe('score = 95?');
    expect(formatDecisionRule({ Field: 'score', Operator: 'Equals' }).configured).toBe(false);
  });
});
