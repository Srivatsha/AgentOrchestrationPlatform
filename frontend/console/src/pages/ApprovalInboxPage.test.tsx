/**
 * File: ApprovalInboxPage.test.tsx
 * The resolve-race reconciliation itself is proven at the hook level in
 * `src/hooks/useResolveApproval.test.tsx` (a fake `IApprovalClient`, per this chunk's Definition
 * of Done); this file proves the page-level composition: the real-data disclosure note renders
 * (corrected 2026-10-30, now that the list is genuinely live - see `ApprovalInboxPage.tsx`'s own
 * header) and the page wires `useApprovalTasks`/`useResolveApproval`/`ApprovalTaskList` together
 * without error.
 */
import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ApprovalInboxPage } from './ApprovalInboxPage';
import { ClientProvider } from '../clients/ClientProvider';
import { AuthProvider } from '../auth/AuthContext';
import { FakeApprovalClient, FakeWorkflowRunReadClient } from '../test/fakeClients';

describe('ApprovalInboxPage', () => {
  it('renders the real-data disclosure note and an empty inbox when signed out', () => {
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
    expect(screen.getByText(/this list is real, live data/i)).toBeInTheDocument();
    expect(screen.getByText('No pending approvals.')).toBeInTheDocument();
  });
});
