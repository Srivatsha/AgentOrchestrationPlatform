/**
 * File: approvalAccess.ts
 * Whether a role is shown approval controls. It mirrors the Gateway's `CanResolveApproval` policy
 * (role Approver or Admin) and is UX only: it hides a link or button the role could not use, and the
 * server's 403 stays the real decision.
 */
import type { Session } from './AuthContext';

/**
 * Tells whether a role should be shown approval links and buttons.
 * @param role The signed-in role, or undefined without a session.
 * @returns True for Approver and Admin.
 */
export function canUseApprovals(role: Session['role'] | undefined): boolean {
  return role === 'Approver' || role === 'Admin';
}
