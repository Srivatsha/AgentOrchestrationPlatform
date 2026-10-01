/**
 * File: ApprovalInboxPage.test.tsx
 * The resolve-race reconciliation itself is proven at the hook level in
 * `src/hooks/useResolveApproval.test.tsx` (a fake `IApprovalClient`, per this chunk's Definition
 * of Done); this file proves the page-level composition: the mock-backed notice renders and the
 * page wires `useApprovalTasks`/`useResolveApproval`/`ApprovalTaskList` together without error.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ApprovalInboxPage } from './ApprovalInboxPage';
import { ClientProvider } from '../clients/ClientProvider';
import { AuthProvider } from '../auth/AuthContext';
import { FakeApprovalClient, FakeWorkflowRunReadClient } from '../test/fakeClients';

describe('ApprovalInboxPage', () => {
  it('renders the mock-backed notice and an empty inbox when signed out', () => {
    render(
      <AuthProvider>
        <ClientProvider
          clients={{
            workflowRunReadClient: new FakeWorkflowRunReadClient(),
            approvalClient: new FakeApprovalClient([]),
          }}
        >
          <ApprovalInboxPage />
        </ClientProvider>
      </AuthProvider>,
    );
    expect(screen.getByText(/backed by a mock/i)).toBeInTheDocument();
    expect(screen.getByText('No pending approvals.')).toBeInTheDocument();
  });
});
