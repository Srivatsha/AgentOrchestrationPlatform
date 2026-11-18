// File: atlasSampleGraph.ts
// The one golden fixture this chunk's dispatch brief calls out by name as "your single best
// validation target": the exact graph tests/AgentPlatform.AgentRunner.Tests/ReplayTests/
// WorkflowReplayTests.cs builds and hard-kill/restart replay-proves end to end against a real
// Worker process - the authoritative serialization of platform-flow-atlas.html §02 (a real cycle
// plus a human-approval node). Node ids, node types, property keys/values, edge ids, and
// conditionTypes below are copied verbatim from that test file's own SeedRealScenarioAsync, so a
// test asserting against this fixture is asserting against the same shape Tier 2.5 already proved
// executes correctly - not a Studio-invented approximation of it.
//
// GRAPH SHAPE (see WorkflowReplayTests.cs's own header for the full prose version):
//   Start (toolkit.http) --Always--> Validate (harness.turn)
//   Validate --Always--> DataValidDecision (decision)
//     --OnFailure--> FixTransform (harness.turn) --Always--> Validate        [[ the loop-back edge ]]
//     --OnSuccess--> HumanApproval (approval.human)
//   HumanApproval --Always--> ApprovedDecision (decision)
//     --OnSuccess--> PostApprovalHttp (toolkit.http) --Always--> Completed (terminal)
//     --OnFailure--> Rejected (terminal, Outcome=Failed)
//
// The cycle Tarjan's algorithm finds here is exactly {Validate, DataValidDecision, FixTransform}.
// Its only non-Always escape edge is DataValidDecision --OnSuccess--> HumanApproval, which leaves
// the cycle - this is the exact case cycleExitRule.ts's own header documents as the reason the
// literal spec wording ("an edge in the cycle") cannot be the intended reading.

import type { WorkflowGraph } from '../types';

export const ATLAS_SAMPLE_GRAPH: WorkflowGraph = {
  startNodeId: 'Start',
  nodes: [
    { nodeId: 'Start', nodeType: 'toolkit.http', displayName: 'Extract Data', properties: { Url: 'https://api.github.com/zen', Method: 'GET' } },
    { nodeId: 'Validate', nodeType: 'harness.turn', displayName: 'Validate', properties: { SystemInstructions: 'Validate the extracted data.' } },
    { nodeId: 'DataValidDecision', nodeType: 'decision', displayName: 'Data valid?', properties: { Field: 'visitCount', Operator: 'GreaterThanOrEqual', ExpectedValue: '2' } },
    { nodeId: 'FixTransform', nodeType: 'harness.turn', displayName: 'Fix / Transform', properties: { SystemInstructions: 'Fix and transform the data.' } },
    { nodeId: 'HumanApproval', nodeType: 'approval.human', displayName: 'Human Approval', properties: { AssigneeRule: 'role:Approver', SlaWindowMinutes: '60' } },
    { nodeId: 'ApprovedDecision', nodeType: 'decision', displayName: 'Approved?', properties: { Field: 'decision', Operator: 'Equals', ExpectedValue: 'Approved' } },
    { nodeId: 'PostApprovalHttp', nodeType: 'toolkit.http', displayName: 'Submit', properties: { Url: 'https://api.github.com/zen', Method: 'GET' } },
    { nodeId: 'Completed', nodeType: 'terminal', displayName: 'Completed', properties: {} },
    { nodeId: 'Rejected', nodeType: 'terminal', displayName: 'Rejected', properties: { Outcome: 'Failed' } },
  ],
  edges: [
    { edgeId: 'e-start-validate', fromNodeId: 'Start', toNodeId: 'Validate', conditionType: 'Always' },
    { edgeId: 'e-validate-decision', fromNodeId: 'Validate', toNodeId: 'DataValidDecision', conditionType: 'Always' },
    { edgeId: 'e-decision-fix', fromNodeId: 'DataValidDecision', toNodeId: 'FixTransform', conditionType: 'OnFailure' },
    { edgeId: 'e-decision-approval', fromNodeId: 'DataValidDecision', toNodeId: 'HumanApproval', conditionType: 'OnSuccess' },
    { edgeId: 'e-fix-validate-LOOP', fromNodeId: 'FixTransform', toNodeId: 'Validate', conditionType: 'Always' },
    { edgeId: 'e-approval-approveddecision', fromNodeId: 'HumanApproval', toNodeId: 'ApprovedDecision', conditionType: 'Always' },
    { edgeId: 'e-approved-postapprovalhttp', fromNodeId: 'ApprovedDecision', toNodeId: 'PostApprovalHttp', conditionType: 'OnSuccess' },
    { edgeId: 'e-postapprovalhttp-completed', fromNodeId: 'PostApprovalHttp', toNodeId: 'Completed', conditionType: 'Always' },
    { edgeId: 'e-approved-rejected', fromNodeId: 'ApprovedDecision', toNodeId: 'Rejected', conditionType: 'OnFailure' },
  ],
};

/** The real connector catalog rows this fixture's "toolkit.http" nodes would see in a live session (build-data-model-migrations' own dev seed) - used by tests exercising buildNodeTypeRegistry against this fixture. */
export const ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES: readonly string[] = ['HttpApi', 'BrowserAutomation', 'Mainframe3270', 'Slack'];
