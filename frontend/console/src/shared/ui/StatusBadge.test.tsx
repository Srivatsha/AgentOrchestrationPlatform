/**
 * File: StatusBadge.test.tsx
 * Proves `StatusBadge` renders purely off `StatusBadgeRegistry` -- every known `RunStatus`
 * resolves to a label without the component needing a code change (OCP), and an unknown value
 * would be a TypeScript error at the call site, not a silent blank badge.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { RunStatusBadge, ApprovalStatusBadge } from './StatusBadge';
import type { RunStatus } from '@/shared/api/types';

describe('RunStatusBadge', () => {
  const allStatuses: RunStatus[] = [
    'Queued',
    'Dispatched',
    'Running',
    'Paused',
    'Retrying',
    'Completed',
    'Failed',
    'Cancelled',
  ];

  it.each(allStatuses)('renders a label for every known run status: %s', (status) => {
    render(<RunStatusBadge status={status} />);
    expect(screen.getByText(status)).toBeInTheDocument();
  });
});

describe('ApprovalStatusBadge', () => {
  it('renders Pending and Resolved', () => {
    const { rerender } = render(<ApprovalStatusBadge status="Pending" />);
    expect(screen.getByText('Pending')).toBeInTheDocument();
    rerender(<ApprovalStatusBadge status="Resolved" />);
    expect(screen.getByText('Resolved')).toBeInTheDocument();
  });
});
