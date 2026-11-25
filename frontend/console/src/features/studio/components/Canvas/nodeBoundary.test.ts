// File: nodeBoundary.test.ts
// Proves the Studio mapping from node type to canvas outline. The outline geometry itself is tested in the
// flow-canvas package (shapes.test.ts).

import { describe, expect, it } from 'vitest';
import { shapeKindOf } from './nodeBoundary';

describe('shapeKindOf', () => {
  it('maps every real node type to the shape NodeShape.tsx actually draws for it', () => {
    expect(shapeKindOf({ typeId: 'decision', category: 'decision' })).toBe('diamond');
    expect(shapeKindOf({ typeId: 'terminal', category: 'control' })).toBe('circle');
    expect(shapeKindOf({ typeId: 'parallel.fork', category: 'control' })).toBe('diamond');
    expect(shapeKindOf({ typeId: 'parallel.join', category: 'control' })).toBe('diamond');
    expect(shapeKindOf({ typeId: 'loop.foreach', category: 'control' })).toBe('rect');
    expect(shapeKindOf({ typeId: 'toolkit.http', category: 'action' })).toBe('rect');
    expect(shapeKindOf({ typeId: 'approval.human', category: 'human' })).toBe('rect');
    expect(shapeKindOf(undefined)).toBe('rect');
  });
});
