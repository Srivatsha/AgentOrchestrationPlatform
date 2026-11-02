/**
 * File: workflowDefinitionClient.test.ts
 * Added 2026-11-01 (Edit Workflow UX gap / show workflow's real name instead of its raw id in
 * Studio). Proves `HttpWorkflowDefinitionClient.updateWorkflow` and `.getWorkflow` against a
 * mocked network (MSW node server), mirroring `HttpWorkflowRunReadClient.test.ts`'s own precedent.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from '../../api/mocks/server';
import { HttpWorkflowDefinitionClient } from './workflowDefinitionClient';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';
import { ApiError } from '../../api/errors';

const client = new HttpWorkflowDefinitionClient();

describe('HttpWorkflowDefinitionClient.updateWorkflow (real client, mocked network)', () => {
  it('sends a PUT with the new name/description to the right URL', async () => {
    let capturedMethod: string | null = null;
    let capturedBody: unknown = null;

    mockServer.use(
      http.put(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/:workflowId`, async ({ request, params }) => {
        capturedMethod = request.method;
        capturedBody = await request.json();
        expect(params.workflowId).toBe('wf-1');
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await client.updateWorkflow('wf-1', 'Renamed Workflow', 'New description');

    expect(capturedMethod).toBe('PUT');
    expect(capturedBody).toEqual({ name: 'Renamed Workflow', description: 'New description' });
  });

  it('throws a 409 ApiError on a real name-conflict response', async () => {
    mockServer.use(
      http.put(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/:workflowId`, () =>
        HttpResponse.json({ error: "A workflow named 'Taken' already exists for tenant 't'." }, { status: 409 }),
      ),
    );

    await expect(client.updateWorkflow('wf-1', 'Taken', null)).rejects.toMatchObject({
      status: 409,
    } satisfies Partial<ApiError>);
  });
});

describe('HttpWorkflowDefinitionClient.getWorkflow (real client, mocked network)', () => {
  it('returns the parsed summary on a real 200 response', async () => {
    mockServer.use(
      http.get(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/:workflowId`, () =>
        HttpResponse.json({
          workflowId: 'wf-1',
          name: 'Invoice Automation',
          description: null,
          projectId: null,
          createdAtUtc: '2026-01-01T00:00:00Z',
        }),
      ),
    );

    const summary = await client.getWorkflow('wf-1');
    expect(summary?.name).toBe('Invoice Automation');
  });

  it('returns null (never throws) on a real 404 - the workflow is not visible to this tenant', async () => {
    mockServer.use(http.get(`${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/:workflowId`, () => new HttpResponse(null, { status: 404 })));

    const summary = await client.getWorkflow('ghost');
    expect(summary).toBeNull();
  });
});
