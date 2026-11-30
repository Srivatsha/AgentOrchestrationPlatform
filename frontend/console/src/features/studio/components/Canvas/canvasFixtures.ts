// File: canvasFixtures.ts
// Graphs for the canvas readability tests (2026-11-29, owner screenshots of the Swyft Demo "Performer" and "Exception
// Resolver"): long step names, many On error lines into one end, decision chains with Yes and No into ends, two approvals
// in a row, and a For Each saved through the API (nodes and edges only, no positions, so the auto layout draws it).
// Test support only.

import type { WorkflowGraph } from '../../domain/types';
import { edge, node } from '../../domain/loops/loopFixtures';

/** A decision rule that reads "amount > 10000?". */
const BIG_AMOUNT = { Field: 'amount', Operator: 'GreaterThan', ExpectedValue: '10000' };

/** The Performer: about 16 steps with long names, a decision, an approval, and six portal steps that each send On error to one failed end. */
export function performerGraph(): WorkflowGraph {
  const portal = ['5a. Portal targets (fixed selectors)', '5b. Open the portal', '5c. Type the user name (secure, from the login)', '5d. Type the password (secure, from the login)', '5e. Sign in to the portal', '5f. Submit the invoice form'];
  const nodes = [
    node('start', 'tool.run', {}, '1. Receive the invoice from the email intake'),
    node('dec', 'decision', BIG_AMOUNT, '2. Process the invoice: over 10,000?'),
    node('appr', 'approval.human', {}, '2b. Approver signs off a large invoice'),
    node('read', 'tool.run', {}, '3-4. Read the PDF and extract the contents'),
    ...portal.map((name, i) => node(`p${i}`, 'tool.run', {}, name)),
    node('arch', 'tool.run', {}, '6. Archive the invoice and the portal receipt'),
    node('fail', 'terminal', { Outcome: 'Failed' }, 'Portal unavailable (on-error path)'),
    node('done', 'terminal', { Outcome: 'Succeeded' }, 'Invoice submitted'),
  ];
  const edges = [
    edge('start', 'dec'),
    edge('dec', 'appr', 'OnSuccess'),
    edge('dec', 'read', 'OnFailure'),
    edge('appr', 'read', 'OnSuccess'),
    edge('read', 'p0'),
    ...portal.slice(1).map((_, i) => edge(`p${i}`, `p${i + 1}`)),
    edge('p5', 'arch'),
    edge('arch', 'done'),
    ...portal.map((_, i) => edge(`p${i}`, 'fail', 'OnFailure')),
  ];
  return { startNodeId: 'start', nodes, edges };
}

/**
 * A For Each as the API saves it: read, the loop, an 8-step body with a decision (Yes and No rejoin) and the loop-back from the last step, an after-loop step and an end.
 * The loop's first OnSuccess edge is the body entry, exactly the rule the Runner walks (ExecuteForEachAsync).
 */
export function apiForEachGraph(): WorkflowGraph {
  const body = ['6a. Line filters', '6b. PO line (ERP)', '6d. Receipt filters', '6e. Goods receipt lines', '6f. A goods receipt exists', '6g. Price variance is computed', '6h. Short quantity is computed', '6i. Record the line result'];
  return {
    startNodeId: 'read',
    nodes: [
      node('read', 'file.read_table', {}, '5. Read the invoice lines'),
      node('loop', 'loop.foreach', {}, '6. For each invoice line (three-way match)'),
      ...body.map((name, i) => (i === 4 ? node(`b${i}`, 'decision', { Field: 'receipt', Operator: 'Equals', ExpectedValue: 'found' }, name) : node(`b${i}`, 'tool.run', {}, name))),
      node('after', 'tool.run', {}, '7. Summarise the match result'),
      node('end', 'terminal', { Outcome: 'Succeeded' }, 'Match complete'),
    ],
    edges: [
      edge('read', 'loop'),
      edge('loop', 'b0', 'OnSuccess'),
      edge('b0', 'b1'),
      edge('b1', 'b2'),
      edge('b2', 'b3'),
      edge('b3', 'b4'),
      edge('b4', 'b5', 'OnSuccess'),
      edge('b4', 'b6', 'OnFailure'),
      edge('b5', 'b7'),
      edge('b6', 'b7'),
      edge('b7', 'loop', 'OnSuccess'),
      edge('loop', 'after', 'Always'),
      edge('after', 'end'),
    ],
  };
}

/** Three decisions in a chain; every No (and the last Yes) goes to its own end with a caption. */
export function decisionChainGraph(): WorkflowGraph {
  return {
    startNodeId: 'start',
    nodes: [
      node('start', 'tool.run', {}, '8. Match result is computed'),
      node('d1', 'decision', { Field: 'duplicate', Operator: 'Equals', ExpectedValue: 'no' }, '9. The invoice is not a duplicate'),
      node('d2', 'decision', { Field: 'receipt', Operator: 'Equals', ExpectedValue: 'found' }, '11b. Missing goods receipt?'),
      node('d3', 'decision', { Field: 'variance', Operator: 'LessThan', ExpectedValue: '2' }, '12. Price variance is within tolerance'),
      node('t1', 'terminal', { Outcome: 'Failed' }, 'Duplicate invoice (Business)'),
      node('t2', 'terminal', { Outcome: 'Failed' }, 'Missing goods receipt (Business)'),
      node('t3', 'terminal', { Outcome: 'Succeeded' }, 'Price variance accepted within tolerance'),
      node('t4', 'terminal', { Outcome: 'Failed' }, 'Short quantity (Business)'),
    ],
    edges: [
      edge('start', 'd1'),
      edge('d1', 'd2', 'OnSuccess'),
      edge('d1', 't1', 'OnFailure'),
      edge('d2', 'd3', 'OnSuccess'),
      edge('d2', 't2', 'OnFailure'),
      edge('d3', 't3', 'OnSuccess'),
      edge('d3', 't4', 'OnFailure'),
    ],
  };
}

/** Two approvals in a row; both rejections, and the second approval, end in the same two ends. */
export function twoApprovalsGraph(): WorkflowGraph {
  return {
    startNodeId: 'start',
    nodes: [
      node('start', 'tool.run', {}, '14. Prepare the payment'),
      node('a1', 'approval.human', {}, '15a. First approval (Business)'),
      node('a2', 'approval.human', {}, '15b. Second approval (Admin)'),
      node('paid', 'terminal', { Outcome: 'Succeeded' }, 'Payment released'),
      node('no', 'terminal', { Outcome: 'Failed' }, 'Payment not approved'),
    ],
    edges: [edge('start', 'a1'), edge('a1', 'a2', 'OnSuccess'), edge('a2', 'paid', 'OnSuccess'), edge('a1', 'no', 'OnFailure'), edge('a2', 'no', 'OnFailure'), edge('start', 'paid', 'OnFailure')],
  };
}
