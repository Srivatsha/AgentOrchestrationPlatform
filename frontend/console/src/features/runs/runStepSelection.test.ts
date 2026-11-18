// File: runStepSelection.test.ts
// Proves the `?step=` value round-trips: a bare node id means its latest visit, `nodeId#visit` one visit.

import { describe, expect, it } from 'vitest';
import { makeStep } from '@/shared/test/runFixtures';
import { parseStepParam, resolveSelectedStep, stepToParam } from './runStepSelection';

describe('runStepSelection', () => {
  const first = makeStep('check', 'Failed', 1);
  const second = makeStep('check', 'Succeeded', 3, { visit: 2 });
  const steps = [first, makeStep('fix', 'Succeeded', 2), second];

  it('reads absent, plain and visit-specific values', () => {
    expect(parseStepParam(null)).toBeNull();
    expect(parseStepParam('check')).toEqual({ nodeId: 'check', visit: null });
    expect(parseStepParam('check#1')).toEqual({ nodeId: 'check', visit: 1 });
    expect(parseStepParam('check#x')).toEqual({ nodeId: 'check#x', visit: null });
  });

  it('writes a bare id for the latest visit and nodeId#visit for an earlier one', () => {
    expect(stepToParam(second, steps)).toBe('check');
    expect(stepToParam(first, steps)).toBe('check#1');
  });

  it('resolves to the latest visit, a named visit, or null for a node with no step', () => {
    expect(resolveSelectedStep({ nodeId: 'check', visit: null }, steps)).toBe(second);
    expect(resolveSelectedStep({ nodeId: 'check', visit: 1 }, steps)).toBe(first);
    expect(resolveSelectedStep({ nodeId: 'done', visit: null }, steps)).toBeNull();
    expect(resolveSelectedStep(null, steps)).toBeNull();
  });
});
