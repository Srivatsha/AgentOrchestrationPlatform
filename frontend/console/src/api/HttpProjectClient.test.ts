/**
 * File: HttpProjectClient.test.ts
 * Added 2026-11-01 (Edit Project UX gap). Proves `HttpProjectClient.updateProject` against a
 * mocked network (MSW node server, not a fake interface) - mirroring
 * `HttpWorkflowRunReadClient.test.ts`'s own precedent for exercising the real client/`apiFetch`
 * plumbing end to end, including the 409-name-conflict mapping `ProjectsPage.tsx`'s Edit dialog
 * branches on.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpProjectClient } from './HttpProjectClient';
import { ApiError } from './errors';

const client = new HttpProjectClient();

describe('HttpProjectClient.updateProject (real client, mocked network)', () => {
  it('sends a PUT with the new name/description to the right URL', async () => {
    let capturedMethod: string | null = null;
    let capturedBody: unknown = null;

    mockServer.use(
      http.put('/api/v1/projects/:projectId', async ({ request, params }) => {
        capturedMethod = request.method;
        capturedBody = await request.json();
        expect(params.projectId).toBe('project-1');
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await client.updateProject('project-1', 'Renamed Project', 'New description');

    expect(capturedMethod).toBe('PUT');
    expect(capturedBody).toEqual({ name: 'Renamed Project', description: 'New description' });
  });

  it('throws a 409 ApiError on a real name-conflict ProblemDetails response', async () => {
    mockServer.use(
      http.put('/api/v1/projects/:projectId', () =>
        HttpResponse.json({ title: "A project named 'Taken' already exists in tenant 't'." }, { status: 409 }),
      ),
    );

    await expect(client.updateProject('project-1', 'Taken', null)).rejects.toMatchObject({
      status: 409,
    } satisfies Partial<ApiError>);
  });
});
