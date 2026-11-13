/**
 * File: permissionMatrix.test.tsx
 * Proves the agent catalog read action (`agent.view`) is in the permission matrix and answers from the
 * server code `agents.view`: held means allowed, a different code means denied.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ACTION_PERMISSIONS, useCanDo } from './permissionMatrix';
import { AuthContextTestHarness } from './testHarness';

/** Prints whether the signed-in user may view agents. */
function Probe() {
  return <output data-testid="out">{String(useCanDo('agent.view'))}</output>;
}

describe('permission matrix: agent.view', () => {
  it('maps agent.view to the agents.view server code', () => {
    expect(ACTION_PERMISSIONS['agent.view']).toBe('agents.view');
  });

  it.each([
    [['agents.view'], 'true'],
    [['runs.view'], 'false'],
  ])('with codes %j answers %s', (codes, expected) => {
    render(
      <AuthContextTestHarness session={null} permissions={codes}>
        <Probe />
      </AuthContextTestHarness>,
    );
    expect(screen.getByTestId('out')).toHaveTextContent(expected);
  });
});
