// File: registry.ts
// Assembles the five real, replay-proven node type definitions into one lookup map - the single
// seam the canvas, palette, property editor, and validator all depend on (component-technical-
// specification.md §2's OCP bullet: "new node types... added by registering an
// INodeTypeDefinition... without modifying the canvas engine"). A future sixth node type is added
// by writing one more nodeTypes/*.ts file and one more line in buildNodeTypeRegistry - nothing
// else in this codebase special-cases a node type by name/switch statement.

import { approvalHumanNodeType } from './approvalHumanNodeType';
import { decisionNodeType } from './decisionNodeType';
import { harnessTurnNodeType } from './harnessTurnNodeType';
import type { INodeTypeDefinition } from './INodeTypeDefinition';
import { terminalNodeType } from './terminalNodeType';
import { buildToolkitHttpNodeType } from './toolkitHttpNodeType';

/** A typeId -> INodeTypeDefinition lookup map, in palette display order. */
export type NodeTypeRegistry = ReadonlyMap<string, INodeTypeDefinition>;

/**
 * Builds the node type registry for one Studio session.
 *
 * Steps:
 * 1. Build "toolkit.http" with its ConnectorType enum seeded from the real connector catalog
 *    (component-technical-specification.md §2 Deliverable 1 / Architect decision (3)) - the only
 *    node type whose schema varies per session; every other node type's schema is fixed.
 * 2. Compose the four fixed node types (harness.turn, decision, approval.human, terminal)
 *    alongside it.
 * 3. Index all five by typeId into a Map, so a lookup by a GraphNode's own nodeType string is
 *    O(1) everywhere else in this codebase.
 */
export function buildNodeTypeRegistry(catalogConnectorTypes: readonly string[]): NodeTypeRegistry {
  const definitions: INodeTypeDefinition[] = [
    buildToolkitHttpNodeType(catalogConnectorTypes),
    harnessTurnNodeType,
    decisionNodeType,
    approvalHumanNodeType,
    terminalNodeType,
  ];

  return new Map(definitions.map((def) => [def.typeId, def]));
}
