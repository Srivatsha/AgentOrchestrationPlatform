// File: frames.test.ts
// Proves the pure frame rules: the bounds a frame takes (members, empty, nested, overlapping, collapsed, missing
// positions, both flow directions) and the collapse routing (members hidden, crossing lines re-attached to the owner box,
// internal lines dropped, nested collapse, no duplicate lines).

import { describe, expect, it } from 'vitest';
import {
  FRAME_EMPTY_GAP,
  FRAME_HEADER_HEIGHT,
  FRAME_HEADER_HEIGHT_WITH_PROGRESS,
  FRAME_HEADER_TEXT_HEIGHT,
  FRAME_PADDING,
  collapseFrames,
  computeFrameBounds,
  frameHeaderHeight,
  type FlowFrameData,
} from './frames';
import { NODE_HEIGHT, NODE_WIDTH, type NodePosition } from './types';

/** Builds a frame with sensible defaults. */
function frame(id: string, owner: string, members: string[], over: Partial<FlowFrameData> = {}): FlowFrameData {
  return { id, variant: 'loop', ownerNodeId: owner, memberNodeIds: members, collapsed: false, header: { title: id }, ...over };
}

const positions = new Map<string, NodePosition>([
  ['loop', { x: 40, y: 40 }],
  ['a', { x: 280, y: 40 }],
  ['b', { x: 520, y: 40 }],
  ['after', { x: 760, y: 40 }],
]);

describe('computeFrameBounds', () => {
  it('surrounds the members with padding and leaves room for the header on top', () => {
    const bounds = computeFrameBounds([frame('f', 'loop', ['a', 'b'])], positions, 'horizontal').get('f')!;
    expect(bounds.x).toBe(280 - FRAME_PADDING);
    expect(bounds.y).toBe(40 - FRAME_PADDING - FRAME_HEADER_HEIGHT);
    expect(bounds.width).toBe(520 + NODE_WIDTH - 280 + 2 * FRAME_PADDING);
    expect(bounds.height).toBe(NODE_HEIGHT + 2 * FRAME_PADDING + FRAME_HEADER_HEIGHT);
  });

  it('gives a frame the same bounds with or without progress, so Studio and the run page draw the same frame', () => {
    const plain = frame('f', 'loop', ['a']);
    const watched = frame('f', 'loop', ['a'], { progress: { value: 1, max: 2, text: 'Row 1 of 2' } });
    expect(frameHeaderHeight(watched)).toBe(FRAME_HEADER_HEIGHT_WITH_PROGRESS);
    expect(frameHeaderHeight(plain)).toBe(frameHeaderHeight(watched));
    expect(computeFrameBounds([watched], positions, 'horizontal').get('f')).toEqual(computeFrameBounds([plain], positions, 'horizontal').get('f'));
  });

  it('keeps the progress row below the title and subtitle block, inside the header band', () => {
    // Title and subtitle occupy the top FRAME_HEADER_TEXT_HEIGHT units after a 6 unit inset; the progress text box (13 high) and bar (to +62) sit below it and inside the band.
    const textBottom = 6 + FRAME_HEADER_TEXT_HEIGHT;
    const progressTextTop = FRAME_HEADER_HEIGHT - 20;
    const barBottom = FRAME_HEADER_HEIGHT - 6 + 4;
    expect(progressTextTop).toBeGreaterThanOrEqual(textBottom);
    expect(barBottom).toBeLessThanOrEqual(FRAME_HEADER_HEIGHT);
  });

  it('reserves an empty area beside the owner when there are no members (horizontal)', () => {
    const bounds = computeFrameBounds([frame('f', 'loop', [])], positions, 'horizontal').get('f')!;
    expect(bounds.x).toBe(40 + NODE_WIDTH + FRAME_EMPTY_GAP);
    expect(bounds.width).toBe(NODE_WIDTH + 2 * FRAME_PADDING);
  });

  it('reserves the empty area below the owner in vertical layout', () => {
    const bounds = computeFrameBounds([frame('f', 'loop', [])], positions, 'vertical').get('f')!;
    expect(bounds.y).toBe(40 + NODE_HEIGHT + FRAME_EMPTY_GAP);
  });

  it('draws an outer frame larger than the frame nested inside it', () => {
    const inner = frame('inner', 'x', ['b']);
    const outer = frame('outer', 'loop', ['a', 'b'], {});
    const bounds = computeFrameBounds([outer, inner], positions, 'horizontal');
    const i = bounds.get('inner')!;
    const o = bounds.get('outer')!;
    expect(o.x).toBeLessThanOrEqual(i.x - FRAME_PADDING);
    expect(o.y).toBeLessThan(i.y);
    expect(o.x + o.width).toBeGreaterThan(i.x + i.width);
  });

  it('does not crash on identical or overlapping member sets, and ignores members without a position', () => {
    const bounds = computeFrameBounds([frame('one', 'loop', ['a', 'ghost']), frame('two', 'loop', ['a', 'ghost']), frame('three', 'loop', ['a', 'b'])], positions, 'horizontal');
    expect(bounds.size).toBe(3);
    expect(bounds.get('one')).toEqual(bounds.get('two'));
  });

  it('leaves a frame out when neither its owner nor its members have a position', () => {
    expect(computeFrameBounds([frame('f', 'nobody', ['ghost'])], positions, 'horizontal').size).toBe(0);
  });

  it('collapsed frames take the owner box', () => {
    const bounds = computeFrameBounds([frame('f', 'loop', ['a', 'b'], { collapsed: true })], positions, 'horizontal').get('f')!;
    expect(bounds).toEqual({ x: 40, y: 40, width: NODE_WIDTH, height: NODE_HEIGHT });
  });
});

describe('collapseFrames', () => {
  const nodes = ['loop', 'a', 'b', 'after'].map((id) => ({ id }));
  const edges = [
    { id: 'in', from: 'loop', to: 'a' },
    { id: 'ab', from: 'a', to: 'b' },
    { id: 'back', from: 'b', to: 'loop' },
    { id: 'out', from: 'loop', to: 'after' },
  ];

  it('changes nothing when no frame is collapsed', () => {
    const view = collapseFrames(nodes, edges, [frame('f', 'loop', ['a', 'b'])]);
    expect(view.nodes).toHaveLength(4);
    expect(view.edges).toHaveLength(4);
    expect(view.hiddenNodeIds.size).toBe(0);
  });

  it('hides the members and the lines between them, keeping the line out of the box', () => {
    const view = collapseFrames(nodes, edges, [frame('f', 'loop', ['a', 'b'], { collapsed: true })]);
    expect(view.nodes.map((n) => n.id)).toEqual(['loop', 'after']);
    expect(view.edges.map((e) => e.id)).toEqual(['out']);
    expect([...view.hiddenNodeIds].sort()).toEqual(['a', 'b']);
  });

  it('re-attaches a line that crosses the border to the owner box', () => {
    const crossing = [...edges, { id: 'late', from: 'b', to: 'other' }, { id: 'early', from: 'other', to: 'a' }];
    const view = collapseFrames([...nodes, { id: 'other' }], crossing, [frame('f', 'loop', ['a', 'b'], { collapsed: true })]);
    const late = view.edges.find((e) => e.id === 'late')!;
    const early = view.edges.find((e) => e.id === 'early')!;
    expect(late).toMatchObject({ from: 'loop', to: 'other' });
    expect(early).toMatchObject({ from: 'other', to: 'loop' });
  });

  it('does not stack a re-attached line on top of an existing line with the same ends', () => {
    const view = collapseFrames(nodes, [...edges, { id: 'dup', from: 'b', to: 'after' }], [frame('f', 'loop', ['a', 'b'], { collapsed: true })]);
    expect(view.edges.filter((e) => e.from === 'loop' && e.to === 'after')).toHaveLength(1);
  });

  it('collapsing an outer frame hides an inner frame and its owner too', () => {
    const nested = [{ id: 'outer' }, { id: 'inner' }, { id: 'x' }, { id: 'y' }, { id: 'end' }];
    const nestedEdges = [
      { id: 'o1', from: 'outer', to: 'inner' },
      { id: 'i1', from: 'inner', to: 'x' },
      { id: 'i2', from: 'x', to: 'inner' },
      { id: 'o2', from: 'inner', to: 'y' },
      { id: 'o3', from: 'y', to: 'outer' },
      { id: 'o4', from: 'outer', to: 'end' },
    ];
    const frames = [frame('o', 'outer', ['inner', 'x', 'y'], { collapsed: true }), frame('i', 'inner', ['x'], { collapsed: true })];
    const view = collapseFrames(nested, nestedEdges, frames);
    expect(view.nodes.map((n) => n.id)).toEqual(['outer', 'end']);
    expect(view.frames.map((f) => f.id)).toEqual(['o']);
    expect(view.edges.map((e) => e.id)).toEqual(['o4']);
  });

  it('keeps an inner collapsed frame when only it is collapsed', () => {
    const view = collapseFrames(nodes, edges, [frame('f', 'loop', ['a'], { collapsed: true })]);
    expect(view.frames).toHaveLength(1);
    expect(view.nodes.map((n) => n.id)).toEqual(['loop', 'b', 'after']);
  });
});
