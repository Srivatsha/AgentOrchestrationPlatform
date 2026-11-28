// File: frameDrop.test.ts
// Proves what a finished drag means for frames: a loose step released inside a frame joins, a body step released outside
// leaves, staying inside changes nothing, and a For Each never joins or leaves by dragging.

import { describe, expect, it } from 'vitest';
import type { FlowFrameData, NodePosition } from '@flow-canvas';
import { decideFrameDrop } from './frameDrop';

const frame: FlowFrameData = { id: 'loop', variant: 'loop', ownerNodeId: 'loop', memberNodeIds: ['a', 'b'], collapsed: false, header: { title: 'For each row' } };
const base = new Map<string, NodePosition>([
  ['loop', { x: 40, y: 100 }],
  ['a', { x: 300, y: 100 }],
  ['b', { x: 540, y: 100 }],
  ['loose', { x: 40, y: 400 }],
  ['after', { x: 800, y: 100 }],
]);

describe('decideFrameDrop', () => {
  it('reports a loose step released inside the frame as joining it', () => {
    const positions = new Map(base).set('loose', { x: 420, y: 110 });
    expect(decideFrameDrop([frame], positions, 'horizontal', 'loose')).toEqual({ kind: 'into', loopNodeId: 'loop' });
  });

  it('reports nothing for a loose step released outside every frame', () => {
    expect(decideFrameDrop([frame], base, 'horizontal', 'loose')).toBeNull();
  });

  it('reports a body step released well outside its frame as leaving it, even though the live frame stretched to follow it', () => {
    const positions = new Map(base).set('b', { x: 540, y: 500 });
    expect(decideFrameDrop([frame], positions, 'horizontal', 'b')).toEqual({ kind: 'out', loopNodeId: 'loop' });
  });

  it('reports nothing for a body step moved but still inside the frame', () => {
    const positions = new Map(base).set('b', { x: 320, y: 110 });
    expect(decideFrameDrop([frame], positions, 'horizontal', 'b')).toBeNull();
  });

  it('never joins or leaves for a For Each itself', () => {
    expect(decideFrameDrop([frame], base, 'horizontal', 'loop')).toBeNull();
  });

  it('ignores collapsed frames and unknown nodes', () => {
    const positions = new Map(base).set('loose', { x: 420, y: 110 });
    expect(decideFrameDrop([{ ...frame, collapsed: true }], positions, 'horizontal', 'loose')).toBeNull();
    expect(decideFrameDrop([frame], base, 'horizontal', 'ghost')).toBeNull();
  });

  it('picks the smallest frame when frames are nested', () => {
    const inner: FlowFrameData = { id: 'inner', variant: 'loop', ownerNodeId: 'inner', memberNodeIds: ['b'], collapsed: false, header: { title: 'inner' } };
    const positions = new Map(base).set('inner', { x: 300, y: 300 }).set('loose', { x: 540, y: 112 });
    expect(decideFrameDrop([frame, inner], positions, 'horizontal', 'loose')).toEqual({ kind: 'into', loopNodeId: 'inner' });
  });
});
