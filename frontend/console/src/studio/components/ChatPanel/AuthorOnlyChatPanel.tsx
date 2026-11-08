// File: AuthorOnlyChatPanel.tsx
// Added 2026-11-08 (build-console-design-system, owner-approved follow-up): the AI chat panel edits the
// workflow graph, so it is offered only to people who hold `workflows.author`. Without it nothing is
// rendered (no panel, no composer). While the permission codes load or when the lookup failed the answer
// is "no" (fail closed), as everywhere else in the Console. UX only: the Gateway still decides.
import { PERMISSIONS, useHasPermission } from '../../../auth/permissions';
import { WorkflowStudioChatPanel, type WorkflowStudioChatPanelProps } from './WorkflowStudioChatPanel';

/**
 * Renders the Studio chat panel for authors and nothing for everyone else.
 * @param props The chat panel's own props, passed straight through.
 * @returns The chat panel, or null when the user lacks `workflows.author`.
 */
export function AuthorOnlyChatPanel(props: WorkflowStudioChatPanelProps) {
  const canAuthor = useHasPermission(PERMISSIONS.workflowsAuthor);
  if (!canAuthor) return null;
  return <WorkflowStudioChatPanel {...props} />;
}
