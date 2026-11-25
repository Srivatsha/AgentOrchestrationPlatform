// File: nodeBoundary.ts
// Maps a Studio node type to the outline the canvas draws for it. The geometry that meets a line to an
// outline (boundary points, ports) is generic and lives in the flow-canvas package (shapes.ts); only
// the Studio-specific question "which outline does this node type get" stays here, and it must stay
// consistent with how NodeShape.tsx draws each type.

import type { ShapeKind } from '@flow-canvas';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import { isTerminalDefinition } from '../../domain/nodeTypes/terminalNodeType';
import { isParallelGateway } from './gatewayInfo';

/**
 * Maps a node type to the shape NodeShape.tsx renders for it.
 *
 * Steps:
 * 1. A decision (category) is a diamond, and so are the two parallel gateways (fork and join, drawn with a plus), so their lines leave from corners.
 * 2. The terminal type (by type id; the 'control' category is wider) is a circle.
 * 3. Everything else, including for-each and call-workflow, is a rectangle.
 */
export function shapeKindOf(definition: Pick<INodeTypeDefinition, 'typeId' | 'category'> | undefined): ShapeKind {
  if (definition?.category === 'decision' || isParallelGateway(definition?.typeId)) return 'diamond';
  if (isTerminalDefinition(definition)) return 'circle';
  return 'rect';
}
