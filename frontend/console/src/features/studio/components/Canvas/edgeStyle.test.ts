// File: edgeStyle.test.ts
// Proves the Studio edge style: plain-word labels per node type and condition, colours (token variables),
// dash, decision and fork corner ports (both layouts), fan trunks, the loop-closing edge, run state and the
// screen-reader name. The routing and drawing are tested in the flow-canvas package.

import { describe, expect, it } from 'vitest';
import type { GraphEdge } from '../../domain/types';
import { edgeWords, sourcePortFor, studioEdgeStyle } from './edgeStyle';

const edge = (conditionType: GraphEdge['conditionType']): GraphEdge => ({ edgeId: 'e1', fromNodeId: 'a', toNodeId: 'b', conditionType });
const plain = { isCycleMember: false, isLoopClose: false, isSelected: false };

describe('edgeWords', () => {
  it('decision: OnSuccess is Yes and OnFailure is No; Always has no word', () => {
    expect(edgeWords('OnSuccess', 'decision')).toEqual({ label: 'Yes', tone: 'yes' });
    expect(edgeWords('OnFailure', 'decision')).toEqual({ label: 'No', tone: 'no' });
    expect(edgeWords('Always', 'decision')).toEqual({});
  });

  it('human approval: OnSuccess is Approved', () => {
    expect(edgeWords('OnSuccess', 'approval.human')).toEqual({ label: 'Approved', tone: 'approved' });
  });

  it('any other node: OnFailure is On error; OnSuccess and Always are unlabelled', () => {
    for (const type of ['toolkit.http', 'parallel.fork', 'loop.foreach', 'approval.human', undefined]) {
      expect(edgeWords('OnFailure', type)).toEqual({ label: 'On error', tone: 'error' });
    }
    expect(edgeWords('OnSuccess', 'toolkit.http')).toEqual({});
    expect(edgeWords('Always', 'toolkit.http')).toEqual({});
  });
});

describe('sourcePortFor side facing the target', () => {
  it('sends No out of the left corner when its target sits left of the decision (vertical)', () => {
    expect(sourcePortFor('OnFailure', 'decision', 'vertical', -200)).toBe('left');
    expect(sourcePortFor('OnFailure', 'decision', 'vertical', 200)).toBe('right');
    expect(sourcePortFor('OnFailure', 'decision', 'vertical', 0)).toBe('right');
  });

  it('sends No out of the top corner when its target sits above the decision (horizontal)', () => {
    expect(sourcePortFor('OnFailure', 'decision', 'horizontal', -150)).toBe('top');
    expect(sourcePortFor('OnFailure', 'decision', 'horizontal', 150)).toBe('bottom');
  });

  it('owner screenshot: Yes target off to the right, No target straight below: Yes leaves right, No leaves bottom (vertical)', () => {
    expect(sourcePortFor('OnSuccess', 'decision', 'vertical', 235)).toBe('right');
    expect(sourcePortFor('OnFailure', 'decision', 'vertical', 0, false)).toBe('bottom');
  });

  it('Yes in line keeps the flow corner and an in-line No then uses the side corner', () => {
    expect(sourcePortFor('OnSuccess', 'decision', 'vertical', 10)).toBe('bottom');
    expect(sourcePortFor('OnFailure', 'decision', 'vertical', 0, true)).toBe('right');
    expect(sourcePortFor('OnSuccess', 'decision', 'vertical', -200)).toBe('left');
  });
});

describe('sourcePortFor', () => {
  it('decision corners, horizontal layout: Yes right, No bottom', () => {
    expect(sourcePortFor('OnSuccess', 'decision', 'horizontal')).toBe('right');
    expect(sourcePortFor('OnFailure', 'decision', 'horizontal')).toBe('bottom');
  });

  it('decision corners, vertical layout: Yes bottom, No right', () => {
    expect(sourcePortFor('OnSuccess', 'decision', 'vertical')).toBe('bottom');
    expect(sourcePortFor('OnFailure', 'decision', 'vertical')).toBe('right');
  });

  it('fork: branches leave the flow corner and OnFailure the other corner', () => {
    expect(sourcePortFor('Always', 'parallel.fork', 'horizontal')).toBe('right');
    expect(sourcePortFor('OnFailure', 'parallel.fork', 'horizontal')).toBe('bottom');
    expect(sourcePortFor('OnFailure', 'parallel.fork', 'vertical')).toBe('right');
  });

  it('other nodes and a decision Always edge leave the choice to the canvas', () => {
    expect(sourcePortFor('OnSuccess', 'toolkit.http', 'horizontal')).toBeUndefined();
    expect(sourcePortFor('Always', 'decision', 'horizontal')).toBeUndefined();
  });
});

describe('studioEdgeStyle', () => {
  it('leaves an Always edge unlabelled and soft', () => {
    const style = studioEdgeStyle({ edge: edge('Always'), ...plain }, undefined);
    expect(style.label).toBeUndefined();
    expect(style.color).toBe('var(--color-ink-soft)');
    expect(style.dashed).toBe(false);
  });

  it('draws Yes green, No orange near the source, and names them for screen readers', () => {
    const yes = studioEdgeStyle({ edge: edge('OnSuccess'), ...plain, sourceTypeId: 'decision' }, undefined);
    expect(yes.label).toBe('Yes');
    expect(yes.labelPosition).toBe('source');
    expect(yes.color).toBe('var(--color-success)');
    expect(yes.sourcePort).toBe('right');
    expect(yes.ariaLabel).toContain('Yes');
    const no = studioEdgeStyle({ edge: edge('OnFailure'), ...plain, sourceTypeId: 'decision' }, undefined);
    expect(no.label).toBe('No');
    expect(no.color).toBe('var(--color-flow-no)');
    expect(no.dashed).toBe(false);
    expect(no.sourcePort).toBe('bottom');
  });

  it('draws Approved gold and On error red and dashed', () => {
    expect(studioEdgeStyle({ edge: edge('OnSuccess'), ...plain, sourceTypeId: 'approval.human' }, undefined)).toMatchObject({ label: 'Approved', color: 'var(--color-human)' });
    expect(studioEdgeStyle({ edge: edge('OnFailure'), ...plain, sourceTypeId: 'toolkit.http' }, undefined)).toMatchObject({ label: 'On error', color: 'var(--color-danger)', dashed: true });
  });

  it('labels the loop-closing edge "retry loop" in its own colour, mid-line, and names it for screen readers', () => {
    const style = studioEdgeStyle({ edge: edge('Always'), isCycleMember: true, isLoopClose: true, isSelected: false }, undefined);
    expect(style.label).toBe('retry loop');
    expect(style.labelPosition).toBe('middle');
    expect(style.ariaLabel).toContain('loop-back retry edge');
    expect(style.ariaLabel).toContain('retry loop');
    expect(style.color).toBe('var(--color-flow-loop)');
    expect(style.trunk).toBeUndefined();
  });

  it('keeps the branch word in front when a Yes or No edge closes the loop', () => {
    expect(studioEdgeStyle({ edge: edge('OnFailure'), isCycleMember: true, isLoopClose: true, isSelected: false, sourceTypeId: 'decision' }, undefined).label).toBe('No · retry loop');
  });

  it('draws a selected edge in accent', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain, isSelected: true }, undefined).color).toBe('var(--color-accent)');
  });

  it('keeps the run view colours: taken accent, untaken muted; the word stays', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain }, 'taken').color).toBe('var(--color-success)');
    const untaken = studioEdgeStyle({ edge: edge('OnFailure'), ...plain, sourceTypeId: 'decision' }, 'untaken');
    expect(untaken.color).toBe('var(--color-ink-muted)');
    expect(untaken.labelColor).toBe('var(--color-ink-muted)');
    expect(untaken.label).toBe('No');
  });

  it('puts fork branches and for-each body on an out trunk and edges into a join on an in trunk entering its flow corner', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain, sourceTypeId: 'parallel.fork' }, undefined).trunk).toBe('out');
    expect(studioEdgeStyle({ edge: edge('OnSuccess'), ...plain, sourceTypeId: 'loop.foreach' }, undefined).trunk).toBe('out');
    const intoJoin = studioEdgeStyle({ edge: edge('Always'), ...plain, sourceTypeId: 'toolkit.http', targetTypeId: 'parallel.join' }, undefined);
    expect(intoJoin.trunk).toBe('in');
    expect(intoJoin.targetPort).toBe('left');
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain, sourceTypeId: 'toolkit.http', targetTypeId: 'parallel.join', direction: 'vertical' }, undefined).targetPort).toBe('top');
  });

  it('fork branches carry no label; the fork OnFailure line is a dashed On error from the bottom corner', () => {
    expect(studioEdgeStyle({ edge: edge('Always'), ...plain, sourceTypeId: 'parallel.fork' }, undefined).label).toBeUndefined();
    const failure = studioEdgeStyle({ edge: edge('OnFailure'), ...plain, sourceTypeId: 'parallel.fork' }, undefined);
    expect(failure).toMatchObject({ label: 'On error', dashed: true, sourcePort: 'bottom' });
    expect(failure.trunk).toBeUndefined();
  });
});
