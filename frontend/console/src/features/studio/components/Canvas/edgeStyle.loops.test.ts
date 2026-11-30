// File: edgeStyle.loops.test.ts
// Proves the For Each wording and look of the three loop lines (into the body, back from the last body step, out of the
// loop) and that the retry-loop styling of every other loop is unchanged.

import { describe, expect, it } from 'vitest';
import type { GraphEdge } from '../../domain/types';
import { FOR_EACH_LINE_COLOR, LOOP_COLOR, studioEdgeStyle } from './edgeStyle';

const edge = (conditionType: GraphEdge['conditionType']): GraphEdge => ({ edgeId: 'e1', fromNodeId: 'a', toNodeId: 'b', conditionType });
const base = { isCycleMember: true, isLoopClose: false, isSelected: false };
const rows = { each: 'Each row', next: 'Next row', after: 'After all rows' };
const items = { each: 'Each item', next: 'Next item', after: 'After all items' };

describe('For Each lines', () => {
  it('labels the line into the body "Each row" in the loop colour, on a pill', () => {
    const style = studioEdgeStyle({ ...base, edge: edge('OnSuccess'), sourceTypeId: 'loop.foreach', loopRole: 'body-entry', loopWords: rows }, undefined);
    expect(style.label).toBe('Each row');
    expect(style.labelPill).toBe(true);
    expect(style.color).toBe(FOR_EACH_LINE_COLOR);
    expect(style.labelColor).toBe(FOR_EACH_LINE_COLOR);
    expect(style.dashed).toBe(false);
  });

  it('draws the loop-back gold and dashed, labelled "Next row", mid-line, replacing "retry loop"', () => {
    const style = studioEdgeStyle({ ...base, isLoopClose: true, edge: edge('OnSuccess'), sourceTypeId: 'tool.run', targetTypeId: 'loop.foreach', loopRole: 'loop-back', loopWords: rows }, undefined);
    expect(style.label).toBe('Next row');
    expect(style.dashed).toBe(true);
    expect(style.color).toBe(FOR_EACH_LINE_COLOR);
    expect(style.labelPosition).toBe('middle');
    expect(style.ariaLabel).toContain('next repetition');
  });

  it('keeps a branch word in front of the loop-back words', () => {
    const style = studioEdgeStyle({ ...base, isLoopClose: true, edge: edge('OnFailure'), sourceTypeId: 'decision', loopRole: 'loop-back', loopWords: rows }, undefined);
    expect(style.label).toBe('No · Next row');
  });

  it('labels the exit line "After all rows" and draws it in the normal edge colour, not the frame gold', () => {
    const style = studioEdgeStyle({ ...base, edge: edge('Always'), sourceTypeId: 'loop.foreach', loopRole: 'exit', loopWords: rows }, undefined);
    expect(style.label).toBe('After all rows');
    expect(style.color).not.toBe(FOR_EACH_LINE_COLOR);
    expect(style.labelPill).toBe(true);
  });

  it('falls back to the item words', () => {
    expect(studioEdgeStyle({ ...base, edge: edge('OnSuccess'), loopRole: 'body-entry', loopWords: items }, undefined).label).toBe('Each item');
    expect(studioEdgeStyle({ ...base, edge: edge('OnSuccess'), loopRole: 'loop-back', loopWords: items }, undefined).label).toBe('Next item');
    expect(studioEdgeStyle({ ...base, edge: edge('Always'), loopRole: 'exit', loopWords: items }, undefined).label).toBe('After all items');
  });

  it('keeps the run view meaning on top: taken is green, untaken is muted', () => {
    const facts = { ...base, edge: edge('OnSuccess'), loopRole: 'loop-back' as const, loopWords: rows };
    expect(studioEdgeStyle(facts, 'taken').color).toBe('var(--color-success)');
    expect(studioEdgeStyle(facts, 'untaken').color).toBe('var(--color-ink-muted)');
  });

  it('leaves the retry-loop styling of any other loop unchanged', () => {
    const style = studioEdgeStyle({ ...base, isLoopClose: true, edge: edge('Always'), sourceTypeId: 'tool.run', targetTypeId: 'tool.run' }, undefined);
    expect(style.label).toBe('retry loop');
    expect(style.color).toBe(LOOP_COLOR);
    expect(style.dashed).toBe(false);
  });
});
