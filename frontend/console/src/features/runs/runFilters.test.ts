/**
 * File: runFilters.test.ts
 * Proves the Runs page's URL <-> server-filter conversion: filters survive a round trip through the
 * query string, "All projects" is the absence of `projectId`, a project tab overrides it, and the
 * inclusive "To" day becomes the Gateway's exclusive end.
 */
import { describe, expect, it } from 'vitest';
import { dateRangeProblem, readFilterParams, toRunListFilter, withFilterParam } from './runFilters';

describe('runFilters', () => {
  it('reads each filter from the query string and treats an absent projectId as All projects', () => {
    const p = readFilterParams(new URLSearchParams('status=Failed&workflowId=w1&from=2026-01-01&to=2026-01-31'));
    expect(p).toEqual({ status: 'Failed', workflowId: 'w1', projectId: '', from: '2026-01-01', to: '2026-01-31', startedByKind: '' });
    expect(toRunListFilter(p).projectId).toBeNull();
  });

  it('drops an unknown status from a hand-edited URL instead of sending it to the server', () => {
    expect(readFilterParams(new URLSearchParams('status=Exploded')).status).toBe('');
  });

  it('sets and clears one filter without disturbing other parameters such as the project tab', () => {
    const set = withFilterParam(new URLSearchParams('tab=runs'), 'status', 'Paused');
    expect(set.toString()).toBe('tab=runs&status=Paused');
    expect(withFilterParam(set, 'status', '').toString()).toBe('tab=runs');
  });

  it("makes the project tab's project win over the URL", () => {
    const p = readFilterParams(new URLSearchParams('projectId=other'));
    expect(toRunListFilter(p, 'tab-project').projectId).toBe('tab-project');
  });

  it('turns an inclusive To day into the start of the next day, and a From day into its own start', () => {
    const f = toRunListFilter(readFilterParams(new URLSearchParams('from=2026-03-05&to=2026-03-05')));
    expect(new Date(f.from!).getTime()).toBe(new Date(2026, 2, 5).getTime());
    expect(new Date(f.to!).getTime()).toBe(new Date(2026, 2, 6).getTime());
  });

  it('reads Started by from the URL, drops an unknown kind, and sends nothing for Anyone', () => {
    expect(toRunListFilter(readFilterParams(new URLSearchParams('startedByKind=Email'))).startedByKind).toBe('Email');
    expect(readFilterParams(new URLSearchParams('startedByKind=Robot')).startedByKind).toBe('');
    expect(toRunListFilter(readFilterParams(new URLSearchParams(''))).startedByKind).toBeNull();
  });

  it('flags a back-to-front range', () => {
    expect(dateRangeProblem(readFilterParams(new URLSearchParams('from=2026-02-01&to=2026-01-01')))).toMatch(/after/);
    expect(dateRangeProblem(readFilterParams(new URLSearchParams('from=2026-01-01&to=2026-01-01')))).toBeNull();
  });
});
