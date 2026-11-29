/**
 * File: QueueAddSummary.test.tsx
 * Added 2026-11-28 (build-queue-dispatch). Proves the run page reads an Add to work queue output by its shape: one item shows its id and reference, a bulk add shows the added and
 * skipped counts, a replay shows the "Already added" badge, and anything else (another step's output, shortened text) is ignored. Values are plain text.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { parseQueueAddOutput, QueueAddSummary } from './QueueAddSummary';

describe('parseQueueAddOutput', () => {
  it('reads a single item output', () => {
    const r = parseQueueAddOutput('{"itemId":"i1","duplicate":false,"queueId":"q1","batchId":"March","reference":"INV-1"}', false);
    expect(r).toMatchObject({ kind: 'single', itemId: 'i1', reference: 'INV-1', batchId: 'March', duplicate: false });
  });

  it('reads a bulk output with its counts', () => {
    const r = parseQueueAddOutput('{"added":7,"skipped":2,"itemIds":["a"],"duplicate":false,"queueId":"q1"}', false);
    expect(r).toMatchObject({ kind: 'bulk', added: 7, skipped: 2 });
  });

  it('ignores other outputs, shortened text and non-JSON', () => {
    expect(parseQueueAddOutput('{"rows":[]}', false)).toBeNull();
    expect(parseQueueAddOutput('{"queueId":"q1"}', false)).toBeNull();
    expect(parseQueueAddOutput('{"itemId":"i1","queueId":"q1"}', true)).toBeNull();
    expect(parseQueueAddOutput('nope', false)).toBeNull();
    expect(parseQueueAddOutput(null, false)).toBeNull();
  });
});

describe('QueueAddSummary', () => {
  it('shows the item id and reference, and no badge for a first add', () => {
    render(<QueueAddSummary result={{ kind: 'single', itemId: 'i1', reference: 'INV-1', batchId: null, added: null, skipped: null, duplicate: false }} />);
    expect(screen.getByTestId('queue-add-item-id')).toHaveTextContent('i1');
    expect(screen.getByTestId('queue-add-reference')).toHaveTextContent('INV-1');
    expect(screen.queryByTestId('queue-add-duplicate')).toBeNull();
  });

  it('shows the Already added badge for a replay', () => {
    render(<QueueAddSummary result={{ kind: 'single', itemId: 'i1', reference: null, batchId: null, added: null, skipped: null, duplicate: true }} />);
    expect(screen.getByTestId('queue-add-duplicate')).toHaveTextContent('Already added');
  });

  it('shows the added and skipped counts of a bulk add, and the reference as plain text', () => {
    render(<QueueAddSummary result={{ kind: 'bulk', itemId: null, reference: null, batchId: '<b>x</b>', added: 7, skipped: 2, duplicate: false }} />);
    expect(screen.getByTestId('queue-add-added')).toHaveTextContent('7');
    expect(screen.getByTestId('queue-add-skipped')).toHaveTextContent('2');
    expect(screen.getByText('<b>x</b>')).toBeInTheDocument();
  });
});
