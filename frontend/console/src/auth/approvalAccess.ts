/**
 * File: approvalAccess.ts
 * Whether the signed-in user is shown approval controls: a thin wrapper over the one permission
 * hook (`approvals.resolve`). UX only: it hides a link or button the user could not use, and the
 * server's 403 stays the real decision.
 */
import { PERMISSIONS, useHasPermission } from './permissions';

/**
 * Tells whether the signed-in user should be shown approval links and buttons.
 * @returns True when the session holds `approvals.resolve` (false while loading or after a failed lookup).
 */
export function useCanUseApprovals(): boolean {
  return useHasPermission(PERMISSIONS.approvalsResolve);
}
