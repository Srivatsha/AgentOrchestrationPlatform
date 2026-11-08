/**
 * File: permissions.test.tsx
 * Proves the one permission rule: `answerPermission` and `useHasPermission` allow only a held code,
 * say nothing while loading, and fail closed without an auth context or after a failed lookup.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { answerPermission, useHasPermission, usePermissionAnswer } from './permissions';
import { AuthContextTestHarness } from './testHarness';

/** Prints the answer and boolean for `runs.start`. */
function Probe() {
  const answer = usePermissionAnswer('runs.start');
  const has = useHasPermission('runs.start');
  return <output data-testid="out">{`${answer}:${has}`}</output>;
}

describe('answerPermission', () => {
  it('answers allowed or denied from ready codes, and passes loading and failed through', () => {
    expect(answerPermission({ status: 'ready', codes: ['runs.start'] }, 'runs.start')).toBe('allowed');
    expect(answerPermission({ status: 'ready', codes: ['runs.view'] }, 'runs.start')).toBe('denied');
    expect(answerPermission({ status: 'ready', codes: [] }, 'runs.start')).toBe('denied');
    expect(answerPermission({ status: 'loading' }, 'runs.start')).toBe('loading');
    expect(answerPermission({ status: 'failed' }, 'runs.start')).toBe('failed');
  });
});

describe('useHasPermission', () => {
  it.each([
    [['runs.start'], 'allowed:true'],
    [['runs.view'], 'denied:false'],
    [{ status: 'loading' as const }, 'loading:false'],
    [{ status: 'failed' as const }, 'failed:false'],
  ])('maps %j to %s', (permissions, expected) => {
    render(
      <AuthContextTestHarness session={null} permissions={permissions}>
        <Probe />
      </AuthContextTestHarness>,
    );
    expect(screen.getByTestId('out')).toHaveTextContent(expected);
  });

  it('fails closed with no auth provider at all', () => {
    render(<Probe />);
    expect(screen.getByTestId('out')).toHaveTextContent('failed:false');
  });
});
