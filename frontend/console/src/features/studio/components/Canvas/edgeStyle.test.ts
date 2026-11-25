// File: edgeStyle.test.ts
// Proves the Studio edge style: colours (token variables), label wording and screen-reader name per
// condition, loop-closing edge and run state. The routing and drawing are tested in the flow-canvas package.

import { describe, expect, it } from 'vitest';
import type { GraphEdge } from '../../domain/types';
import { studioEdgeStyle } from './edgeStyle';

const edge = (conditionType: GraphEdge['conditionType']): GraphEdge => ({ edgeId: 'e1', fromNodeId: 'a', toNodeId: 'b', conditionType });
const plain = { isCycleMember: false, isLoopClose: false, isSelected: false };

describe('studioEdgeStyle', () => {
  it('leaves an Always edge unlabelled and soft', () => {
    const style = studioEdgeStyle({ edge: edge('Always'), ...plain }, undefined);
    expect(style.label).toBeUndefined();
    expect(style.color).toBe('var(--color-ink-soft)');
  });

  it('labels OnSuccess and OnFailure with the condition name', () => {
    expect(studioEdgeStyle({ edge: edge('OnSuccess'), ...plain }, undefined).label).toBe('OnSuccess');
    expect(studioEdgeStyle({ edge: edge('OnFailure'), ...plain }, undefined).label).toBe('OnFailure');
  });

  it('labels the loop-closing edge with "(retry loop)" even when Always, and names it for screen readers', () => {
    const style = studioEdgeStyle({ edge: edge('Always'), isCycleMember: true, isLoopClose: true, isSelected: false }, undefined);
    expect(style.label).toBe('Always (retry loop)');
    expect(style.ariaLabel).toContain('loop-back retry edge');
    expect(style.color).toBe('var(--color-accent)');
  });

  it('draws a selected edge in accent', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain, isSelected: true }, undefined).color).toBe('var(--color-accent)');
  });

  it('keeps the run view colours: taken accent, untaken muted', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain }, 'taken').color).toBe('var(--color-accent)');
    const untaken = studioEdgeStyle({ edge: edge('OnFailure'), ...plain }, 'untaken');
    expect(untaken.color).toBe('var(--color-ink-muted)');
    expect(untaken.labelColor).toBe('var(--color-ink-muted)');
  });
});
