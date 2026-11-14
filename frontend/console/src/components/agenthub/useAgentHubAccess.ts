/**
 * File: useAgentHubAccess.ts
 * Added 2026-11-13 (build-library-console). What the signed-in user may do in the Agent Hub, in one place, so
 * no component keeps its own copy of a rule. UX only: the server re-checks every call and its refusal is what
 * actually stops a request. `isTenantAdmin` decides whether the Studio caps block and the agent editor may read
 * the tenant maximum (`GET /api/v1/agents/settings` is tenant-administrator only; asking anyway is 403 noise).
 * The Console has no separate admin flag, so an administrator is the holder of both `agents.manage` (the
 * route's permission) and `personas.manage` (held by the Admin persona), the same rule `useLlmAccess` uses.
 */
import { PERMISSIONS, useHasPermission } from '../../auth/permissions';
import { useCanDo } from '../../auth/permissionMatrix';

/** The Agent Hub's access answers. All false while permissions load or after a failed lookup. */
export interface AgentHubAccess {
  readonly canCreateAgent: boolean;
  readonly canEditAgent: boolean;
  readonly canPublishAgent: boolean;
  readonly canArchiveAgent: boolean;
  readonly canCreateTool: boolean;
  readonly canEditTool: boolean;
  readonly canPublishTool: boolean;
  /** May archive and unarchive tools and list archived ones (`tools.archive`: Admin and Project Owner). */
  readonly canArchiveTool: boolean;
  /** A tenant administrator: the only caller the tenant tool-call maximum is read for. */
  readonly isTenantAdmin: boolean;
}

/**
 * Reads the Agent Hub permissions of the signed-in user.
 * @returns The access flags.
 * @remarks Steps: ask the permission matrix for each action once; the tenant administrator needs agents.manage and personas.manage.
 */
export function useAgentHubAccess(): AgentHubAccess {
  const manageAgents = useHasPermission(PERMISSIONS.agentsManage);
  const admin = useHasPermission(PERMISSIONS.personasManage);
  return {
    canCreateAgent: useCanDo('agent.create'),
    canEditAgent: useCanDo('agent.edit'),
    canPublishAgent: useCanDo('agent.publish'),
    canArchiveAgent: useCanDo('agent.archive'),
    canCreateTool: useCanDo('tool.create'),
    canEditTool: useCanDo('tool.edit'),
    canPublishTool: useCanDo('tool.publish'),
    canArchiveTool: useCanDo('tool.archive'),
    isTenantAdmin: manageAgents && admin,
  };
}
