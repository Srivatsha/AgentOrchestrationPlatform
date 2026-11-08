/**
 * File: useCanPromote.tsx
 * The ONE seam through which the release console decides whether the signed-in user is offered
 * Promote / Roll back: the `workflows.promote` permission code from `GET /api/v1/session/me`. Advisory
 * UX only. The server still refuses what it does not allow (the permission itself, maker-checker and
 * separate-approver rules) and those refusals are shown verbatim by the promotion panel.
 */
import { PERMISSIONS, useHasPermission } from '../auth/permissions';

/**
 * Whether the signed-in user should be offered Promote / Roll back.
 * @returns True when the session holds `workflows.promote` (false while loading or after a failed lookup).
 */
export function useCanPromote(): boolean {
  return useHasPermission(PERMISSIONS.workflowsPromote);
}
