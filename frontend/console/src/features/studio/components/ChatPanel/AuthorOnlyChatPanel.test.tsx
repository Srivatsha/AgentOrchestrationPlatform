// File: AuthorOnlyChatPanel.test.tsx
// Proves the Studio chat panel is offered only with the workflow-author permission: shown with the code, hidden
// without it, while permissions load, and when the permission lookup failed (fail closed). The real
// panel is replaced by a stub so only the gate is under test.
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AuthContextTestHarness } from '@/features/auth/testHarness';
import type { PermissionState } from '@/features/auth/AuthContext';
import { AuthorOnlyChatPanel } from './AuthorOnlyChatPanel';

vi.mock('./WorkflowStudioChatPanel', () => ({ WorkflowStudioChatPanel: () => <div data-testid="chat-panel">chat</div> }));

/** Renders the gate as a user holding `permissions`; the chat props are irrelevant to the stub. */
function renderGate(permissions: readonly string[] | PermissionState) {
  render(
    <AuthContextTestHarness session={null} permissions={permissions}>
      <AuthorOnlyChatPanel {...({} as React.ComponentProps<typeof AuthorOnlyChatPanel>)} />
    </AuthContextTestHarness>,
  );
}

describe('AuthorOnlyChatPanel', () => {
  it('shows the chat panel to a user with the workflow-author permission', () => {
    renderGate([PERMISSIONS.workflowsAuthor]);
    expect(screen.getByTestId('chat-panel')).toBeInTheDocument();
  });

  it('hides it from a user without the workflow-author permission', () => {
    renderGate([PERMISSIONS.workflowsView, PERMISSIONS.runsView]);
    expect(screen.queryByTestId('chat-panel')).toBeNull();
  });

  it.each([
    ['while permissions load', { status: 'loading' } as PermissionState],
    ['when the lookup failed', { status: 'failed' } as PermissionState],
  ])('hides it %s', (_name, permissions) => {
    renderGate(permissions);
    expect(screen.queryByTestId('chat-panel')).toBeNull();
  });
});
