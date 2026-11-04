// File: workflowTemplates.ts
// The starter gallery. Every template here uses only node types that exist in the node type registry
// and is required (workflowTemplates.test.ts) to pass the real GraphValidator with zero blocking issues,
// so applying one never hands the author a graph that Save version would refuse. Property values are
// plausible placeholders the author is expected to edit (example.com URLs, role names), never secrets.
// The atlas template reuses the replay-proven fixture instead of a second copy, so the two cannot drift.

import { ATLAS_SAMPLE_GRAPH } from '../__fixtures__/atlasSampleGraph';
import type { WorkflowGraph } from '../types';

/** One entry in the gallery. */
export interface WorkflowTemplate {
  readonly id: string;
  readonly name: string;
  readonly description: string;
  readonly graph: WorkflowGraph;
}

const simpleAgentGraph: WorkflowGraph = {
  startNodeId: 'agent',
  nodes: [
    { nodeId: 'agent', nodeType: 'harness.turn', displayName: 'Run the agent', properties: { SystemInstructions: 'Complete the task described in the run input and report the result.' } },
    { nodeId: 'done', nodeType: 'terminal', displayName: 'Done', properties: {} },
  ],
  edges: [{ edgeId: 'e-agent-done', fromNodeId: 'agent', toNodeId: 'done', conditionType: 'Always' }],
};

const approvalGateGraph: WorkflowGraph = {
  startNodeId: 'draft',
  nodes: [
    { nodeId: 'draft', nodeType: 'harness.turn', displayName: 'Draft the output', properties: { SystemInstructions: 'Prepare the draft for review.' } },
    { nodeId: 'review', nodeType: 'approval.human', displayName: 'Human review', properties: { AssigneeRule: 'role:Approver', SlaWindowMinutes: '60' } },
    { nodeId: 'approved', nodeType: 'decision', displayName: 'Approved?', properties: { Field: 'decision', Operator: 'Equals', ExpectedValue: 'Approved' } },
    { nodeId: 'publish', nodeType: 'harness.turn', displayName: 'Finalize', properties: { SystemInstructions: 'Finalize and deliver the approved output.' } },
    { nodeId: 'completed', nodeType: 'terminal', displayName: 'Completed', properties: {} },
    { nodeId: 'rejected', nodeType: 'terminal', displayName: 'Rejected', properties: { Outcome: 'Failed' } },
  ],
  edges: [
    { edgeId: 'e-draft-review', fromNodeId: 'draft', toNodeId: 'review', conditionType: 'Always' },
    { edgeId: 'e-review-approved', fromNodeId: 'review', toNodeId: 'approved', conditionType: 'Always' },
    { edgeId: 'e-approved-publish', fromNodeId: 'approved', toNodeId: 'publish', conditionType: 'OnSuccess' },
    { edgeId: 'e-approved-rejected', fromNodeId: 'approved', toNodeId: 'rejected', conditionType: 'OnFailure' },
    { edgeId: 'e-publish-completed', fromNodeId: 'publish', toNodeId: 'completed', conditionType: 'Always' },
  ],
};

const parallelFanOutGraph: WorkflowGraph = {
  startNodeId: 'plan',
  nodes: [
    { nodeId: 'plan', nodeType: 'harness.turn', displayName: 'Plan the work', properties: { SystemInstructions: 'Split the request into two independent research tasks.' } },
    { nodeId: 'fork', nodeType: 'parallel.fork', displayName: 'Fan out', properties: {} },
    { nodeId: 'branchA', nodeType: 'harness.turn', displayName: 'Research A', properties: { SystemInstructions: 'Research the first topic.' } },
    { nodeId: 'branchB', nodeType: 'harness.turn', displayName: 'Research B', properties: { SystemInstructions: 'Research the second topic.' } },
    { nodeId: 'join', nodeType: 'parallel.join', displayName: 'Wait for both', properties: {} },
    { nodeId: 'summarize', nodeType: 'harness.turn', displayName: 'Combine results', properties: { SystemInstructions: 'Combine both research results into one summary.' } },
    { nodeId: 'done', nodeType: 'terminal', displayName: 'Done', properties: {} },
  ],
  edges: [
    { edgeId: 'e-plan-fork', fromNodeId: 'plan', toNodeId: 'fork', conditionType: 'Always' },
    { edgeId: 'e-fork-a', fromNodeId: 'fork', toNodeId: 'branchA', conditionType: 'Always' },
    { edgeId: 'e-fork-b', fromNodeId: 'fork', toNodeId: 'branchB', conditionType: 'Always' },
    { edgeId: 'e-a-join', fromNodeId: 'branchA', toNodeId: 'join', conditionType: 'Always' },
    { edgeId: 'e-b-join', fromNodeId: 'branchB', toNodeId: 'join', conditionType: 'Always' },
    { edgeId: 'e-join-summarize', fromNodeId: 'join', toNodeId: 'summarize', conditionType: 'Always' },
    { edgeId: 'e-summarize-done', fromNodeId: 'summarize', toNodeId: 'done', conditionType: 'Always' },
  ],
};

const pollAndNotifyGraph: WorkflowGraph = {
  startNodeId: 'check',
  nodes: [
    { nodeId: 'check', nodeType: 'toolkit.http', displayName: 'Check status', properties: { Url: 'https://api.github.com/zen', Method: 'GET' } },
    { nodeId: 'ready', nodeType: 'decision', displayName: 'Ready?', properties: { Field: 'statusCode', Operator: 'Equals', ExpectedValue: '200' } },
    { nodeId: 'pause', nodeType: 'wait.timer', displayName: 'Wait 5 minutes', properties: { Duration: '5', Unit: 'minutes' } },
    { nodeId: 'recheck', nodeType: 'toolkit.http', displayName: 'Check again', properties: { Url: 'https://api.github.com/zen', Method: 'GET' } },
    { nodeId: 'notify', nodeType: 'notify.webhook', displayName: 'Notify the team', properties: { WebhookUrl: 'https://example.com/hooks/replace-me', Message: 'The status check finished.' } },
    { nodeId: 'done', nodeType: 'terminal', displayName: 'Done', properties: {} },
  ],
  edges: [
    { edgeId: 'e-check-ready', fromNodeId: 'check', toNodeId: 'ready', conditionType: 'Always' },
    { edgeId: 'e-ready-notify', fromNodeId: 'ready', toNodeId: 'notify', conditionType: 'OnSuccess' },
    { edgeId: 'e-ready-pause', fromNodeId: 'ready', toNodeId: 'pause', conditionType: 'OnFailure' },
    { edgeId: 'e-pause-recheck', fromNodeId: 'pause', toNodeId: 'recheck', conditionType: 'Always' },
    { edgeId: 'e-recheck-notify', fromNodeId: 'recheck', toNodeId: 'notify', conditionType: 'Always' },
    { edgeId: 'e-notify-done', fromNodeId: 'notify', toNodeId: 'done', conditionType: 'Always' },
  ],
};

/** The gallery, in display order. Ids are stable (used as React keys and test handles). */
export const WORKFLOW_TEMPLATES: readonly WorkflowTemplate[] = [
  { id: 'simple-agent', name: 'Single agent step', description: 'One AI agent turn followed by an end node. The smallest runnable workflow.', graph: simpleAgentGraph },
  { id: 'approval-gate', name: 'Draft, human approval, finalize', description: 'An agent drafts, a person approves or rejects, and the outcome routes accordingly.', graph: approvalGateGraph },
  { id: 'parallel-fan-out', name: 'Parallel research and combine', description: 'Fork into two agent branches, wait for both at a join, then summarize.', graph: parallelFanOutGraph },
  { id: 'poll-and-notify', name: 'Check, wait, retry and notify', description: 'Call an HTTP endpoint, wait on failure and retry once, then post a webhook notification.', graph: pollAndNotifyGraph },
  { id: 'atlas-sample', name: 'Validate, fix and approve (atlas sample)', description: 'The replay-proven reference flow with a validation loop and a human approval step.', graph: ATLAS_SAMPLE_GRAPH },
];
