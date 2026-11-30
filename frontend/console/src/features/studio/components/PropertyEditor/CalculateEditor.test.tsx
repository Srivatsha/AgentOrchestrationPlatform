/**
 * File: CalculateEditor.test.tsx
 * Added 2026-11-30 (build-calculate-step). Tests the Calculate step's settings panel and the Decision's compare-with chooser through the real property editor:
 * the editor shows a line gutter and the coloured copy of the text; the live check lists each output with its type and each bad line with line, column, message and
 * suggestion (with the error line marked in the gutter and underlined); "Insert value from a step" inserts a binding from the existing picker; "Try it with sample values"
 * evaluates the typed samples with the TypeScript engine (exact decimals, an error with its message, text that looks like an expression stays text); the "What you can use" list and
 * the failure note show; the Decision offers "A fixed value" or "Another value from the run" and writes the right property; markup in text is shown inert.
 */
import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { NodePropertyEditor } from './NodePropertyEditor';
import { buildNodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';

const registry = buildNodeTypeRegistry(['HttpApi']);
const noop = () => {};

/** A graph where `po` and `invoice` lead to the node under edit. */
function graphFor(node: GraphNode): WorkflowGraph {
  return {
    startNodeId: 'po',
    nodes: [
      { nodeId: 'po', nodeType: 'transform.set', displayName: 'Purchase order', properties: { Fields: 'unitPrice = 10\nlines = 3' } },
      { nodeId: 'invoice', nodeType: 'transform.calculate', displayName: 'Invoice maths', properties: { Values: 'billed = 12.5\nqty = 4' } },
      node,
    ],
    edges: [
      { edgeId: 'e1', fromNodeId: 'po', toNodeId: 'invoice', conditionType: 'Always' },
      { edgeId: 'e2', fromNodeId: 'invoice', toNodeId: node.nodeId, conditionType: 'Always' },
    ],
  };
}

/** Renders the real property editor for one node, holding its properties in state so typing works. */
function Harness({ initial, nodeType, nodeId }: { initial: Record<string, string>; nodeType: string; nodeId: string }) {
  const [properties, setProperties] = useState(initial);
  const node: GraphNode = { nodeId, nodeType, properties };
  return (
    <NodePropertyEditor
      node={node}
      definition={registry.get(nodeType)}
      isStart={false}
      onPropertyChange={(key, value) => setProperties((p) => ({ ...p, [key]: value }))}
      onDisplayNameChange={noop}
      onSetAsStart={noop}
      onDelete={noop}
      graph={graphFor(node)}
      registry={registry}
    />
  );
}

const valuesBox = () => screen.getByLabelText(/Values to calculate/) as HTMLTextAreaElement;
const type = (value: string) => fireEvent.change(valuesBox(), { target: { value } });

describe('Calculate settings panel', () => {
  it('shows the editor with a line gutter, the check prompt, the vocabulary and the failure note', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{}} />);
    expect(valuesBox()).toBeInTheDocument();
    expect(screen.getByTestId('calculate-gutter')).toHaveTextContent('1');
    expect(screen.getByTestId('calculate-live-check')).toHaveTextContent('Write one value per line');
    const vocabulary = screen.getByTestId('calculate-vocabulary');
    expect(vocabulary).toHaveTextContent('What you can use');
    expect(vocabulary).toHaveTextContent('Math.Round');
    expect(vocabulary).toHaveTextContent('ROUND, ABS, MIN, MAX, SUM, IF');
    expect(vocabulary).toHaveTextContent('.Sum(r => r.Price * r.Quantity)');
    expect(screen.getByTestId('calculate-failure-note')).toHaveTextContent('A failing line stops the step');
    expect(screen.getByTestId('calculate-failure-note')).toHaveTextContent('On error line');
  });

  it('live check lists each output with its type', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'total = 2 * 3\nok = total > 5\nlabel = "x"\nwhen = date("2026-01-31")\nfrom_step = {{nodes.po.output.unitPrice}}' }} />);
    const check = screen.getByTestId('calculate-live-check');
    expect(within(check).getByTestId('calculate-output-total')).toHaveTextContent('number');
    expect(within(check).getByTestId('calculate-output-ok')).toHaveTextContent('yes or no');
    expect(within(check).getByTestId('calculate-output-label')).toHaveTextContent('text');
    expect(within(check).getByTestId('calculate-output-when')).toHaveTextContent('date');
    expect(within(check).getByTestId('calculate-output-from_step')).toHaveTextContent('known when it runs');
    expect(screen.getByTestId('calculate-check-ok')).toBeInTheDocument();
    expect(screen.getByTestId('calculate-gutter')).toHaveTextContent('5');
  });

  it('live check shows a bad line with line, column, message and suggestion, marks the gutter and underlines the word', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'total = 2 * 3\nvariance = totl - 1' }} />);
    const error = screen.getByTestId('calculate-error-2');
    expect(error).toHaveTextContent('Line 2, column 12.');
    expect(error).toHaveTextContent("unknown name 'totl'");
    expect(error).toHaveTextContent("Did you mean 'total'?");
    expect(screen.getByTestId('calculate-gutter-error-2')).toHaveTextContent('!2');
    expect(screen.queryByTestId('calculate-gutter-error-1')).toBeNull();
    const underlined = within(screen.getByTestId('calculate-overlay')).getByText('totl');
    expect(underlined.className).toContain('decoration-wavy');
    expect(valuesBox()).toHaveAttribute('aria-invalid', 'true');
    // The valid line before it still lists as an output.
    expect(screen.getByTestId('calculate-output-total')).toBeInTheDocument();
  });

  it('updates the check as the person types', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{}} />);
    type('a = 1 +');
    expect(screen.getByTestId('calculate-error-1')).toHaveTextContent('Line 1');
    type('a = 1 + 2');
    expect(screen.queryByTestId('calculate-error-1')).toBeNull();
    expect(screen.getByTestId('calculate-output-a')).toBeInTheDocument();
  });

  it('Insert value from a step uses the existing binding picker, including a Calculate step\'s named values', () => {
    render(<Harness nodeId="calc2" nodeType="transform.calculate" initial={{ Values: 'x = ' }} />);
    fireEvent.click(screen.getByRole('button', { name: 'Insert value from a step' }));
    const menu = screen.getByTestId('binding-picker-menu');
    expect(within(menu).getByTestId('binding-source-invoice')).toHaveTextContent('billed');
    fireEvent.click(within(menu).getByRole('menuitem', { name: /billed/ }));
    expect(valuesBox().value).toBe('x = {{nodes.invoice.output.billed}}');
    expect(screen.getByTestId('calculate-output-x')).toBeInTheDocument();
  });

  it('Insert value from a step puts the binding where the caret is', () => {
    render(<Harness nodeId="calc2" nodeType="transform.calculate" initial={{ Values: 'x = 1 + 2' }} />);
    valuesBox().setSelectionRange(4, 5);
    fireEvent.select(valuesBox());
    fireEvent.click(screen.getByRole('button', { name: 'Insert value from a step' }));
    fireEvent.click(within(screen.getByTestId('binding-picker-menu')).getByRole('menuitem', { name: /billed/ }));
    expect(valuesBox().value).toBe('x = {{nodes.invoice.output.billed}} + 2');
  });

  it('Try it with sample values evaluates the typed samples exactly', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'variance = {{nodes.po.output.unitPrice}} - {{nodes.invoice.output.billed}}\nok = abs(variance) <= 0.5\nsame = 0.1 + 0.2 == 0.3' }} />);
    expect(screen.queryByTestId('calculate-try')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Try it with sample values' }));
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.unitPrice}}'), { target: { value: '12.30' } });
    fireEvent.change(screen.getByLabelText('{{nodes.invoice.output.billed}}'), { target: { value: '12.80' } });
    expect(screen.getByTestId('calculate-sample-variance')).toHaveTextContent('-0.5');
    expect(screen.getByTestId('calculate-sample-ok')).toHaveTextContent('yes');
    expect(screen.getByTestId('calculate-sample-same')).toHaveTextContent('yes');
  });

  it('Try it shows the error message when a sample is missing or the calculation fails', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'ratio = 10 / {{nodes.po.output.lines}}' }} />);
    fireEvent.click(screen.getByRole('button', { name: 'Try it with sample values' }));
    expect(screen.getByTestId('calculate-sample-error')).toHaveTextContent("Line 1: '{{nodes.po.output.lines}}' has no value");
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.lines}}'), { target: { value: '0' } });
    expect(screen.getByTestId('calculate-sample-error')).toHaveTextContent('Line 1: cannot divide by zero');
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.lines}}'), { target: { value: '4' } });
    expect(screen.getByTestId('calculate-sample-ratio')).toHaveTextContent('2.5');
  });

  it('Try it can sum a list of sample rows and keeps text that looks like an expression as text', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'received = {{nodes.po.output.rows}}.Sum(r => r.Qty * r.Price)\nnote = join({{nodes.po.output.note}}, "!")' }} />);
    fireEvent.click(screen.getByRole('button', { name: 'Try it with sample values' }));
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.rows}}'), { target: { value: '[{"Qty": 2, "Price": 1.10}, {"Qty": 3, "Price": 2.50}]' } });
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.note}}'), { target: { value: '1 + 2' } });
    expect(screen.getByTestId('calculate-sample-received')).toHaveTextContent('9.7');
    expect(screen.getByTestId('calculate-sample-note')).toHaveTextContent('1 + 2!');
  });

  it('Try it asks for the lines first, and says so when nothing is read from earlier steps', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{}} />);
    fireEvent.click(screen.getByRole('button', { name: 'Try it with sample values' }));
    expect(screen.getByTestId('calculate-try')).toHaveTextContent('Write a line above first.');
    type('a = 1 + 1');
    expect(screen.getByTestId('calculate-try')).toHaveTextContent('read nothing from earlier steps');
    expect(screen.getByTestId('calculate-sample-a')).toHaveTextContent('2');
  });

  it('shows markup and formulas in text as inert text, never as live HTML', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'a = "<img src=x onerror=alert(1)>"\nb = {{nodes.po.output.unitPrice}}' }} />);
    expect(document.querySelector('img')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Try it with sample values' }));
    fireEvent.change(screen.getByLabelText('{{nodes.po.output.unitPrice}}'), { target: { value: '<script>alert(1)</script>' } });
    expect(screen.getByTestId('calculate-sample-a')).toHaveTextContent('<img src=x onerror=alert(1)>');
    expect(screen.getByTestId('calculate-sample-b')).toHaveTextContent('<script>alert(1)</script>');
    expect(document.querySelector('script')).toBeNull();
  });

  it('is keyboard and screen reader friendly: labelled text area, status region, expandable control with state', () => {
    render(<Harness nodeId="calc" nodeType="transform.calculate" initial={{ Values: 'a = 1' }} />);
    expect(valuesBox()).toHaveAccessibleDescription(/Live check/);
    expect(screen.getByRole('status', { name: 'Live check' })).toBeInTheDocument();
    const toggle = screen.getByRole('button', { name: 'Try it with sample values' });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByTestId('calculate-gutter')).toHaveAttribute('aria-hidden', 'true');
    expect(screen.getByTestId('calculate-overlay')).toHaveAttribute('aria-hidden', 'true');
  });
});

describe('Decision compare with', () => {
  const field = '{{nodes.invoice.output.billed}}';

  it('offers A fixed value (the existing box) by default, with existing decisions unchanged', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{ Field: field, Operator: 'Equals', ExpectedValue: '80' }} />);
    expect(screen.getByRole('radio', { name: 'A fixed value' })).toBeChecked();
    expect(screen.getByLabelText(/Expected value/)).toHaveValue('80');
    expect(screen.queryByLabelText(/Value from the run/)).toBeNull();
  });

  it('switching to Another value from the run shows the binding box and the picker, and inserting writes CompareWithBinding', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{ Field: field, Operator: 'Equals', ExpectedValue: '80' }} />);
    fireEvent.click(screen.getByRole('radio', { name: 'Another value from the run' }));
    expect(screen.queryByLabelText(/Expected value/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Insert value from a step' }));
    fireEvent.click(within(screen.getByTestId('binding-picker-menu')).getByRole('menuitem', { name: /qty/ }));
    expect(screen.getByLabelText(/Value from the run/)).toHaveValue('{{nodes.invoice.output.qty}}');
  });

  it('warns when the compare-with is not exactly one binding, and switching back to a fixed value clears it', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{ Field: field, Operator: 'Equals', CompareWithBinding: 'abc {{nodes.invoice.output.qty}}' }} />);
    expect(screen.getByRole('radio', { name: 'Another value from the run' })).toBeChecked();
    expect(screen.getByTestId('decision-compare-with-problem')).toHaveTextContent('exactly one value from the run');
    fireEvent.click(screen.getByRole('radio', { name: 'A fixed value' }));
    expect(screen.getByLabelText(/Expected value/)).toBeInTheDocument();
    expect(screen.queryByTestId('decision-compare-with-problem')).toBeNull();
  });

  it('with both fields set the bound value wins: the panel opens on Another value, hides the fixed box and says the fixed value is ignored', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{ Field: field, Operator: 'Equals', ExpectedValue: '80', CompareWithBinding: '{{nodes.invoice.output.qty}}' }} />);
    expect(screen.getByRole('radio', { name: 'Another value from the run' })).toBeChecked();
    expect(screen.queryByLabelText(/Expected value/)).toBeNull();
    expect(screen.getByLabelText(/Value from the run/)).toHaveValue('{{nodes.invoice.output.qty}}');
    const note = screen.getByTestId('decision-compare-with-replaces');
    expect(note).toHaveTextContent('replaces the fixed expected value');
    expect(note).toHaveTextContent('still stored on this step and is ignored');
  });

  it('says a bound value replaces the fixed one, without the stored-value remark when no fixed value is stored', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{ Field: field, Operator: 'Equals', CompareWithBinding: '{{nodes.invoice.output.qty}}' }} />);
    const note = screen.getByTestId('decision-compare-with-replaces');
    expect(note).toHaveTextContent('replaces the fixed expected value');
    expect(note).not.toHaveTextContent('still stored');
  });

  it('draws Compare with as one labelled group (a fieldset with a legend)', () => {
    render(<Harness nodeId="check" nodeType="decision" initial={{}} />);
    expect(screen.getByRole('group', { name: 'Compare with' })).toBeInTheDocument();
  });
});
