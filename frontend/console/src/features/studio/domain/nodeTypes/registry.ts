// File: registry.ts
// Assembles every node type definition (the five original replay-proven ones plus the flow-control
// and notification types the Agent Runner executes natively) into one lookup map - the single
// seam the canvas, palette, property editor, and validator all depend on (component-technical-
// specification.md §2's OCP bullet: "new node types... added by registering an
// INodeTypeDefinition... without modifying the canvas engine"). A future sixth node type is added
// by writing one more nodeTypes/*.ts file and one more line in buildNodeTypeRegistry - nothing
// else in this codebase special-cases a node type by name/switch statement.

import { calculateNodeType } from './calculateNodeType';
import { agentInvokeNodeType } from './agentInvokeNodeType';
import { approvalHumanNodeType } from './approvalHumanNodeType';
import { dataTransformNodeType } from './dataTransformNodeType';
import { decisionNodeType } from './decisionNodeType';
import { forEachNodeType } from './forEachNodeType';
import { harnessTurnNodeType } from './harnessTurnNodeType';
import type { INodeTypeDefinition } from './INodeTypeDefinition';
import { notifyWebhookNodeType } from './notifyWebhookNodeType';
import { readTableNodeType } from './readTableNodeType';
import { routerNodeType } from './routerNodeType';
import { emailSendNodeType } from './emailSendNodeType';
import { queueAddNodeType, queueReadNodeType } from './queueStepNodeTypes';
import { parallelForkNodeType } from './parallelForkNodeType';
import { parallelJoinNodeType } from './parallelJoinNodeType';
import { subWorkflowNodeType } from './subWorkflowNodeType';
import { terminalNodeType } from './terminalNodeType';
import { toolRunNodeType } from './toolRunNodeType';
import { transformSetNodeType } from './transformSetNodeType';
import type { OperationAvailability } from './operationFields';
import { buildToolkitHttpNodeType } from './toolkitHttpNodeType';
import { waitTimerNodeType } from './waitTimerNodeType';

/** A typeId -> INodeTypeDefinition lookup map, in palette display order. */
export type NodeTypeRegistry = ReadonlyMap<string, INodeTypeDefinition>;

/**
 * Builds the node type registry for one Studio session.
 *
 * Steps:
 * 1. Build "toolkit.http" with its ConnectorType enum seeded from the real connector catalog
 *    (component-technical-specification.md §2 Deliverable 1 / Architect decision (3)) - the only
 *    node type whose schema varies per session; every other node type's schema is fixed.
 * 2. Compose the fixed node types alongside it: harness.turn, agent.invoke, notify.webhook, decision, agent.router (Router),
 *    approval.human, and the flow-control types (wait.timer, parallel.fork, parallel.join,
 *    loop.foreach, workflow.call, terminal). Every one has a matching executor/handler in the
 *    Agent Runner - a type is only registered here once it really runs there.
 * 3. The optional operations availability (from the operations catalog) lets toolkit.http refuse a Planned connector or operation; absent means not known, so nothing is refused on that ground.
 * 4. Index all of them by typeId into a Map, so a lookup by a GraphNode's own nodeType string is
 *    O(1) everywhere else in this codebase.
 */
export function buildNodeTypeRegistry(catalogConnectorTypes: readonly string[], availability?: OperationAvailability): NodeTypeRegistry {
  const definitions: INodeTypeDefinition[] = [
    buildToolkitHttpNodeType(catalogConnectorTypes, availability),
    harnessTurnNodeType,
    agentInvokeNodeType,
    toolRunNodeType,
    readTableNodeType,
    emailSendNodeType,
    queueAddNodeType,
    queueReadNodeType,
    notifyWebhookNodeType,
    decisionNodeType,
    routerNodeType,
    approvalHumanNodeType,
    waitTimerNodeType,
    parallelForkNodeType,
    parallelJoinNodeType,
    forEachNodeType,
    subWorkflowNodeType,
    transformSetNodeType,
    dataTransformNodeType,
    calculateNodeType,
    terminalNodeType,
  ];

  return new Map(definitions.map((def) => [def.typeId, def]));
}
