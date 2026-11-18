/**
 * File: useWorkflowName.test.ts
 * Added 2026-11-01 (show workflow's real name instead of its raw id in Studio). Proves the
 * resolution order useWorkflowName.ts's own header describes: prefer the name already present in
 * the selected project's own workflow list (never a second fetch), and fall back to the single
 * GET lookup only when that list doesn't contain the open workflow at all.
 */
import { describe, expect, it } from 'vitest';
import { renderHook, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { mockServer } from '@/shared/api/mocks/server';
import { useWorkflowIdentity, useWorkflowName } from './useWorkflowName';
import { API_BASE_URL } from '../api/config';

describe('useWorkflowName', () => {
  it('resolves the name from the selected project\'s own workflow list, never calling the single-lookup endpoint', async () => {
    let singleLookupCalled = false;
    mockServer.use(
      http.get(`${API_BASE_URL}/api/v1/workflows`, () =>
        HttpResponse.json([
          { workflowId: 'wf-1', name: 'Invoice Automation', description: null, projectId: 'proj-1', createdAtUtc: '2026-01-01T00:00:00Z' },
        ]),
      ),
      http.get(`${API_BASE_URL}/api/v1/workflows/:workflowId`, () => {
        singleLookupCalled = true;
        return HttpResponse.json({ workflowId: 'wf-1', name: 'Should Not Be Used', description: null, projectId: null, createdAtUtc: '2026-01-01T00:00:00Z' });
      }),
    );

    const { result } = renderHook(() => useWorkflowName('wf-1', 'proj-1'));

    await waitFor(() => expect(result.current).toBe('Invoice Automation'));
    expect(singleLookupCalled).toBe(false);
  });

  it('falls back to the single-workflow GET lookup when the open workflow is not in the selected project\'s own list (e.g. no project selected)', async () => {
    mockServer.use(
      http.get(`${API_BASE_URL}/api/v1/workflows`, () => HttpResponse.json([])),
      http.get(`${API_BASE_URL}/api/v1/workflows/:workflowId`, () =>
        HttpResponse.json({ workflowId: 'wf-2', name: 'Resolved Via Fallback', description: null, projectId: null, createdAtUtc: '2026-01-01T00:00:00Z' }),
      ),
    );

    const { result } = renderHook(() => useWorkflowName('wf-2', null));

    await waitFor(() => expect(result.current).toBe('Resolved Via Fallback'));
  });

  it('returns null when the workflow cannot be resolved at all, leaving the caller to display the raw id', async () => {
    mockServer.use(
      http.get(`${API_BASE_URL}/api/v1/workflows`, () => HttpResponse.json([])),
      http.get(`${API_BASE_URL}/api/v1/workflows/:workflowId`, () => new HttpResponse(null, { status: 404 })),
    );

    const { result } = renderHook(() => useWorkflowName('ghost', null));

    await waitFor(() => expect(result.current).toBeNull());
  });
});

describe('useWorkflowIdentity', () => {
  it('returns the project name from the selected project\'s list hit', async () => {
    mockServer.use(
      http.get(`${API_BASE_URL}/api/v1/workflows`, () =>
        HttpResponse.json([
          { workflowId: 'wf-1', name: 'Intake', description: null, projectId: 'proj-1', projectName: 'Claims', createdAtUtc: '2026-01-01T00:00:00Z' },
        ]),
      ),
    );
    const { result } = renderHook(() => useWorkflowIdentity('wf-1', 'proj-1'));
    await waitFor(() => expect(result.current).toEqual({ name: 'Intake', projectName: 'Claims' }));
  });

  it('returns the project name from the fallback summary when there is no list hit', async () => {
    mockServer.use(
      http.get(`${API_BASE_URL}/api/v1/workflows`, () => HttpResponse.json([])),
      http.get(`${API_BASE_URL}/api/v1/workflows/:workflowId`, () =>
        HttpResponse.json({ workflowId: 'wf-2', name: 'Intake', description: null, projectId: 'proj-2', projectName: 'Underwriting', createdAtUtc: '2026-01-01T00:00:00Z' }),
      ),
    );
    const { result } = renderHook(() => useWorkflowIdentity('wf-2', null));
    await waitFor(() => expect(result.current).toEqual({ name: 'Intake', projectName: 'Underwriting' }));
  });
});
