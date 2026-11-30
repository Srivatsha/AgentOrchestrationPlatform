// File: resolverGraph.ts
// The real node and edge structure of the Swyft Demo "4. Exception Resolver" (copied from the demo builder, 2026-11-29; properties
// trimmed to what drawing needs). It holds a For Each whose body has decisions with side branches that loop back with Always edges.
// Test support only.

import type { EdgeConditionType, WorkflowGraph } from '../../domain/types';
import { edge, node } from '../../domain/loops/loopFixtures';

const Y: EdgeConditionType = 'OnSuccess';
const N: EdgeConditionType = 'OnFailure';
const rule = (field: string, operator: string, expected: string) => ({ Field: field, Operator: operator, ExpectedValue: expected });
const end = (id: string, name: string, outcome: string) => node(id, 'terminal', { Outcome: outcome }, name);

/** The Exception Resolver graph. */
export function resolverGraph(): WorkflowGraph {
  const nodes = [
    node('r_args', 'data.transform', {}, '1. Lookup filters'),
    node('fork', 'parallel.fork', {}, '2. Gather in parallel'),
    node('po_read', 'tool.run', {}, '2a. PO header (ERP)'),
    node('vendor_read', 'tool.run', {}, '2b. Vendor (ERP)'),
    node('inv_read', 'tool.run', {}, '2c. Same invoice already in the ERP?'),
    node('join', 'parallel.join', {}, '3. All lookups done'),
    node('vendor_known', 'decision', rule('vendor.rowCount', 'GreaterThan', '0'), '4a. Vendor exists'),
    node('po_known', 'decision', rule('po.rowCount', 'GreaterThan', '0'), '4b. PO exists'),
    node('not_dup', 'decision', rule('inv.rowCount', 'Equals', '0'), '4c. Not a duplicate (ERP invoice lookup)'),
    node('po_open', 'decision', rule('po.Status', 'NotEquals', 'Closed'), '4d. PO is not Closed'),
    node('lines_in', 'transform.set', {}, '5. Invoice lines'),
    node('each_line', 'loop.foreach', { Source: 'previous', Path: 'lines', MaxItems: '20' }, '6. For each invoice line (three-way match)'),
    node('line_args', 'data.transform', {}, '6a. Line filters'),
    node('po_line', 'tool.run', {}, '6b. PO line (ERP)'),
    node('line_on_po', 'decision', rule('po_line.rowCount', 'GreaterThan', '0'), '6c. Line is on the PO'),
    node('gr_args', 'data.transform', {}, '6d. Receipt filters'),
    node('gr_line', 'tool.run', {}, '6e. Goods receipt lines (ERP)'),
    node('gr_found', 'decision', rule('gr_line.rowCount', 'GreaterThan', '0'), '6f. A goods receipt exists'),
    node('calc_price_variance', 'transform.set', {}, '6g. calc_price_variance'),
    node('calc_short_qty', 'transform.set', {}, '6h. calc_short_qty'),
    node('note_not_on_po', 'transform.set', {}, '6i. Line not on the PO'),
    node('note_missing_gr', 'transform.set', {}, '6j. Line has no goods receipt'),
    node('calc_match_summary', 'transform.set', {}, '7. calc_match_summary'),
    node('match_computed', 'decision', rule('matchStatus', 'Equals', 'COMPUTED'), '8. Match result is computed'),
    node('review_match', 'approval.human', {}, '8b. A person checks the match by hand (the maths is not built yet)'),
    node('classify', 'agent.invoke', {}, '9. Classify the exception (agent, typed result)'),
    node('low_conf', 'decision', rule('confidence', 'LessThan', '0.7'), '10. Confidence is low (under 0.7)'),
    node('review_class', 'approval.human', {}, '10b. A person confirms the classification'),
    node('is_qty', 'decision', rule('category', 'Equals', 'QTY_SHORT'), '11a. Short quantity?'),
    node('is_gr', 'decision', rule('category', 'Equals', 'MISSING_GR'), '11b. Missing goods receipt?'),
    node('small', 'decision', rule('amount', 'LessThan', '1000'), '12. Amount under 1,000?'),
    node('is_price', 'decision', rule('category', 'Equals', 'PRICE_VARIANCE'), '12b. Only a price variance?'),
    node('calc_tolerance', 'transform.set', {}, '12c. calc_tolerance'),
    node('within', 'decision', rule('withinTolerance', 'Equals', 'true'), '12d. Within tolerance'),
    node('mid', 'decision', rule('amount', 'LessThanOrEqual', '10000'), '13. Amount up to 10,000?'),
    node('approve_one', 'approval.human', {}, '14. One approval (Approver)'),
    node('approve_l1', 'approval.human', {}, '15a. First approval (Approver)'),
    node('approve_l2', 'approval.human', {}, '15b. Second approval (Admin)'),
    end('end_approved', 'Approved', 'Succeeded'),
    end('end_price_ok', 'Price variance accepted within tolerance', 'Succeeded'),
    end('end_qty', 'Short quantity (Business)', 'Failed'),
    end('end_gr', 'Missing goods receipt (Business)', 'Failed'),
    end('end_dup', 'Duplicate invoice (Business)', 'Failed'),
    end('end_closed', 'PO closed (Business)', 'Failed'),
    end('end_po', 'PO not found (Business)', 'Failed'),
    end('end_vendor', 'Vendor not found (Business)', 'Failed'),
    end('end_error', 'Resolver error (on-error path)', 'Failed'),
  ];
  const e = (id: string, from: string, to: string, c: EdgeConditionType = 'OnSuccess') => edge(from, to, c, id);
  const edges = [
    e('a1', 'r_args', 'fork'), e('a2', 'fork', 'po_read', 'Always'), e('a3', 'fork', 'vendor_read', 'Always'), e('a4', 'fork', 'inv_read', 'Always'), e('a4x', 'fork', 'end_error', N),
    e('a5', 'po_read', 'join', 'Always'), e('a6', 'vendor_read', 'join', 'Always'), e('a7', 'inv_read', 'join', 'Always'),
    e('b1', 'join', 'vendor_known', 'Always'), e('b2', 'vendor_known', 'po_known', Y), e('b3', 'vendor_known', 'end_vendor', N),
    e('b4', 'po_known', 'not_dup', Y), e('b5', 'po_known', 'end_po', N),
    e('b6', 'not_dup', 'po_open', Y), e('b7', 'not_dup', 'end_dup', N),
    e('b8', 'po_open', 'lines_in', Y), e('b9', 'po_open', 'end_closed', N),
    e('c1', 'lines_in', 'each_line', 'Always'),
    e('c2', 'each_line', 'line_args'), e('c3', 'line_args', 'po_line', 'Always'), e('c4', 'po_line', 'line_on_po', 'Always'),
    e('c5', 'line_on_po', 'gr_args', Y), e('c6', 'line_on_po', 'note_not_on_po', N),
    e('c7', 'gr_args', 'gr_line', 'Always'), e('c8', 'gr_line', 'gr_found', 'Always'),
    e('c9', 'gr_found', 'calc_price_variance', Y), e('c10', 'gr_found', 'note_missing_gr', N),
    e('c11', 'calc_price_variance', 'calc_short_qty', 'Always'),
    e('c12', 'calc_short_qty', 'each_line', 'Always'), e('c13', 'note_not_on_po', 'each_line', 'Always'), e('c14', 'note_missing_gr', 'each_line', 'Always'),
    e('c15', 'each_line', 'calc_match_summary', 'Always'),
    e('d1', 'calc_match_summary', 'match_computed', 'Always'), e('d2', 'match_computed', 'classify', Y), e('d3', 'match_computed', 'review_match', N), e('d4', 'review_match', 'classify', Y),
    e('d5', 'classify', 'low_conf', Y), e('d5x', 'classify', 'end_error', N),
    e('d6', 'low_conf', 'review_class', Y), e('d7', 'low_conf', 'is_qty', N), e('d8', 'review_class', 'is_qty', Y),
    e('f1', 'is_qty', 'end_qty', Y), e('f2', 'is_qty', 'is_gr', N), e('f3', 'is_gr', 'end_gr', Y), e('f4', 'is_gr', 'small', N),
    e('g1', 'small', 'is_price', Y), e('g2', 'small', 'mid', N),
    e('g3', 'is_price', 'calc_tolerance', Y), e('g4', 'is_price', 'approve_one', N), e('g5', 'calc_tolerance', 'within', 'Always'),
    e('g6', 'within', 'end_price_ok', Y), e('g7', 'within', 'approve_one', N),
    e('g8', 'mid', 'approve_one', Y), e('g9', 'mid', 'approve_l1', N),
    e('h1', 'approve_one', 'end_approved', Y), e('h2', 'approve_l1', 'approve_l2', Y), e('h3', 'approve_l2', 'end_approved', Y),
  ];
  return { startNodeId: 'r_args', nodes, edges };
}
