/**
 * File: NodeShapeRunBadge.test.tsx
 * Component test for the run-status badge NodeShape can draw on a canvas node (nothing without a run
 * status; a labelled, announced badge per state). Split out of the old runAndTriggers.test.tsx when
 * Studio's Run drawer moved to the Runs console.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { NodeShape } from './NodeShape';

describe('NodeShape run badge', () => {
  const baseProps = {
    node: { nodeId: 'n1', nodeType: 'toolkit.http', properties: {} },
    definition: undefined,
    position: { x: 0, y: 0 },
    isStart: false,
    isSelected: false,
    hasBlockingIssue: false,
    onSelect: () => {},
    direction: 'horizontal' as const,
    isConnectTarget: false,
    onDragStart: () => {},
    onDragEnd: () => {},
    onConnectStart: () => {},
    onRequestAddNext: () => {},
    onPositionChange: () => {},
  };

  it('draws nothing without a run status', () => {
    render(<svg><NodeShape {...baseProps} /></svg>);
    expect(screen.queryByTestId('node-run-n1')).toBeNull();
  });

  it.each(['running', 'succeeded', 'failed', 'waiting-approval', 'waiting'] as const)('draws a %s badge and announces it', (visual) => {
    render(<svg><NodeShape {...baseProps} runVisual={visual} /></svg>);
    expect(screen.getByTestId('node-run-n1').getAttribute('data-run-visual')).toBe(visual);
    expect(screen.getByTestId('node-n1').getAttribute('aria-label')).toMatch(/run status/);
  });

  it('labels an approval wait on the canvas', () => {
    render(<svg><NodeShape {...baseProps} runVisual="waiting-approval" /></svg>);
    expect(screen.getByText('Waiting for approval')).toBeTruthy();
  });
});
