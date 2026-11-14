/**
 * File: permissionMatrix.ts
 * Added 2026-11-08 (build-console-permission-gating). The ONE reviewable table that maps every Console
 * action (a button, a menu entry, a panel) to the server permission code that allows it. Components ask
 * `useCanDo('queue.create')` and never name a code themselves, so changing who may do what is a one-line
 * edit here and a reviewer can read the whole policy surface in one screen. Navigation entries and route
 * guards (`navConfig.tsx`, `router.tsx`) gate whole pages rather than actions and keep using `PERMISSIONS`.
 * This is UX only: the server re-checks every call and its refusal is what actually stops a request.
 */
import { PERMISSIONS, answerPermission, useHasPermission, usePermissionState } from './permissions';

/**
 * Action name to the permission code that allows it. Add a row here before gating a new action.
 * Rows are grouped by module; several actions may share one code.
 */
export const ACTION_PERMISSIONS = {
  // Runs
  'run.start': PERMISSIONS.runsStart,
  'run.cancel': PERMISSIONS.runsCancel,
  'run.rerun': PERMISSIONS.runsStart,
  // Approvals
  'approval.resolve': PERMISSIONS.approvalsResolve,
  // Queues
  'queue.create': PERMISSIONS.queuesManage,
  'queue.addItem': PERMISSIONS.queuesManage,
  'queue.requeueItem': PERMISSIONS.queuesManage,
  // Assets
  'asset.create': PERMISSIONS.assetsManage,
  'asset.edit': PERMISSIONS.assetsManage,
  'asset.delete': PERMISSIONS.assetsManage,
  // Projects
  'project.create': PERMISSIONS.projectsManage,
  'project.edit': PERMISSIONS.projectsManage,
  'project.archive': PERMISSIONS.projectsManage,
  // Personas
  'persona.assign': PERMISSIONS.personasManage,
  'persona.revoke': PERMISSIONS.personasManage,
  // LLM settings and usage (tenant-wide actions also need an Admin: see useLlmAccess)
  'project.restore': PERMISSIONS.projectsManage,
  'project.members.manage': PERMISSIONS.projectsManage,
  'users.view': PERMISSIONS.personasManage,
  'llm.manage': PERMISSIONS.llmSettingsManage,
  'llm.keys.manage': PERMISSIONS.llmSettingsManage,
  'usage.view': PERMISSIONS.usageView,
  // Agents (read the agent catalog; added 2026-11-13, build-agent-tool-calling)
  'agent.view': PERMISSIONS.agentsView,
  // Agent Hub (build-library-console). Archiving or unarchiving a tool is deliberately narrower (tools.archive: Admin and Project Owner).
  'agent.create': PERMISSIONS.agentsManage,
  'agent.edit': PERMISSIONS.agentsManage,
  'agent.archive': PERMISSIONS.agentsManage,
  'agent.publish': PERMISSIONS.agentsPublish,
  'tool.create': PERMISSIONS.toolsManage,
  'tool.edit': PERMISSIONS.toolsManage,
  'tool.publish': PERMISSIONS.toolsPublish,
  'tool.archive': PERMISSIONS.toolsArchive,
  // Workflow Studio and release
  'workflow.author': PERMISSIONS.workflowsAuthor,
  'studio.chat': PERMISSIONS.workflowsAuthor,
  'trigger.manage': PERMISSIONS.workflowsAuthor,
  'version.restore': PERMISSIONS.workflowsAuthor,
  'workflow.promote': PERMISSIONS.workflowsPromote,
} as const;

/** The name of a Console action listed in the matrix. */
export type ConsoleAction = keyof typeof ACTION_PERMISSIONS;

/**
 * Whether the signed-in user should be offered an action (false while loading or after a failed lookup).
 * @param action The action name from `ACTION_PERMISSIONS`.
 * @returns True only when the action's permission code is held.
 * @remarks
 * Steps:
 * 1. Look up the action's code in the matrix.
 * 2. Ask the single permission rule (`useHasPermission`) about that code.
 */
export function useCanDo(action: ConsoleAction): boolean {
  return useHasPermission(ACTION_PERMISSIONS[action]);
}

/**
 * Whether the user is definitely unable to do any of the given actions, so a page can show a read-only
 * note. False while the permissions are still loading, so the note never flashes in before the buttons.
 * @param actions The actions the page would otherwise offer.
 * @returns True when the permissions are known (or failed) and none of the actions is allowed.
 * @remarks
 * Steps:
 * 1. Read the session's permission state.
 * 2. While loading, answer false.
 * 3. Otherwise answer true when no listed action is allowed.
 */
export function useIsReadOnly(actions: readonly ConsoleAction[]): boolean {
  const state = usePermissionState();
  if (state.status === 'loading') return false;
  return actions.every((a) => answerPermission(state, ACTION_PERMISSIONS[a]) !== 'allowed');
}
