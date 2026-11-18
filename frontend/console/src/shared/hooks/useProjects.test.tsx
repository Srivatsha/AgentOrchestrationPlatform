/**
 * File: useProjects.test.tsx
 * Proves `useProjects` follows the acting tenant: a tenant switch makes it call `listProjects` again and drops
 * the previous tenant's list straight away, so a consumer outside the tenant-keyed page outlet never shows stale data.
 */
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import { TenantProvider } from '@/features/auth/TenantContext';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IProjectClient, ProjectSummary } from '@/shared/api/IProjectClient';
import { useProjects } from './useProjects';

/**
 * Builds a project summary where only the name matters.
 * @param name The project name.
 * @returns A complete summary.
 */
function project(name: string): ProjectSummary {
  return { projectId: name, tenantId: 't', name, description: null, statusCode: 'Active', createdBy: 'u', createdAt: '' };
}

/** Lists the hook's project names, comma separated. */
function Names() {
  const { projects } = useProjects();
  return <output data-testid="names">{projects.map((p) => p.name).join(',')}</output>;
}

describe('useProjects', () => {
  it('refetches on a tenant change and drops the old tenant list at once', async () => {
    let resolveSecond: (v: ProjectSummary[]) => void = () => {};
    const listProjects = vi
      .fn<() => Promise<ProjectSummary[]>>()
      .mockResolvedValueOnce([project('alpha')])
      .mockImplementationOnce(() => new Promise((r) => (resolveSecond = r)));
    const projectClient = { listProjects } as unknown as IProjectClient;
    const session = (tenantId: string) => ({ userId: 'u', tenantId, expiresAtUtc: new Date('2099-01-01T00:00:00Z') });

    /** Renders the hook under a session whose tenant the test can flip. */
    function Host() {
      const [tenant, setTenant] = useState('tenant-a');
      return (
        <AuthContextTestHarness session={session(tenant)}>
          <ClientProvider clients={{ projectClient }}>
            <TenantProvider>
              <Names />
              <button onClick={() => setTenant('tenant-b')}>switch</button>
            </TenantProvider>
          </ClientProvider>
        </AuthContextTestHarness>
      );
    }

    render(<Host />);
    await waitFor(() => expect(screen.getByTestId('names')).toHaveTextContent('alpha'));
    expect(listProjects).toHaveBeenCalledTimes(1);

    screen.getByRole('button', { name: 'switch' }).click();
    await waitFor(() => expect(listProjects).toHaveBeenCalledTimes(2));
    expect(screen.getByTestId('names')).toBeEmptyDOMElement();

    resolveSecond([project('beta')]);
    await waitFor(() => expect(screen.getByTestId('names')).toHaveTextContent('beta'));
  });
});
