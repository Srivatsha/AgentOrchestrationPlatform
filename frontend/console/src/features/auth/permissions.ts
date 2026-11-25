/**
 * File: permissions.ts
 * The ONE place Console decides whether the signed-in user holds a permission. The codes come from
 * `GET /api/v1/session/me` (held by `AuthContext`); every guard, nav item and action button asks
 * through `useHasPermission` / `usePermissionState` and no component keeps its own copy of a rule.
 * This is UX only: the server re-checks every call and its refusal is what actually stops a request.
 * While the codes are loading nothing is offered and nothing is refused; when the lookup failed the
 * answer is "no" (fail closed).
 * Updated 2026-11-25 (starter agents 2): `answerAnyPermission` / `useAnyPermissionAnswer` for a page two permissions open (Connections: manage or publish).
 */
import { useContext } from 'react';
import { AuthContext, type PermissionState } from './AuthContext';

/** The permission codes the UI gates on (the server's seeded codes). */
export const PERMISSIONS = {
  runsView: 'runs.view',
  runsStart: 'runs.start',
  runsCancel: 'runs.cancel',
  approvalsResolve: 'approvals.resolve',
  workflowsView: 'workflows.view',
  workflowsAuthor: 'workflows.author',
  workflowsPromote: 'workflows.promote',
  personasManage: 'personas.manage',
  projectsManage: 'projects.manage',
  queuesManage: 'queues.manage',
  assetsManage: 'assets.manage',
  llmSettingsManage: 'llm.settings.manage',
  usageView: 'usage.view',
  agentsView: 'agents.view',
  agentsManage: 'agents.manage',
  agentsPublish: 'agents.publish',
  toolsManage: 'tools.manage',
  toolsPublish: 'tools.publish',
  toolsArchive: 'tools.archive',
  connectorsManage: 'connectors.manage',
  connectorsPublish: 'connectors.publish',
  artifactsDownload: 'artifacts.download',
  intakeManage: 'intake.manage',
} as const;

/** The outcome of asking "does the user hold this code": still loading, yes, no, or the lookup failed. */
export type PermissionAnswer = 'loading' | 'allowed' | 'denied' | 'failed';

/**
 * Answers a permission question from a permission state; the single rule everything else calls.
 * @param state The session's permission state.
 * @param code The permission code asked about.
 * @returns `allowed` only when the codes are loaded and contain `code`.
 * @remarks
 * Steps:
 * 1. `loading` and `failed` states pass straight through.
 * 2. A ready state is `allowed` when it contains the code, otherwise `denied`.
 */
export function answerPermission(state: PermissionState, code: string): PermissionAnswer {
  if (state.status === 'loading') return 'loading';
  if (state.status === 'failed') return 'failed';
  return state.codes.includes(code) ? 'allowed' : 'denied';
}

/**
 * Reads the permission state from the auth context; without a provider or a session it fails closed.
 * @returns The current permission state.
 */
export function usePermissionState(): PermissionState {
  const ctx = useContext(AuthContext);
  return ctx?.permissions ?? { status: 'failed' };
}

/**
 * Tells how the current permissions answer one code (loading / allowed / denied / failed).
 * @param code The permission code.
 * @returns The answer.
 */
export function usePermissionAnswer(code: string): PermissionAnswer {
  return answerPermission(usePermissionState(), code);
}

/**
 * Whether the signed-in user should be offered something that needs `code` (false while loading or
 * after a failed lookup, so no action flashes in and none is shown when the state is unknown).
 * @param code The permission code, for example `runs.start`.
 * @returns True only when the code is held.
 */
export function useHasPermission(code: string): boolean {
  return usePermissionAnswer(code) === 'allowed';
}

/**
 * Answers "does the user hold at least one of these codes" (a page that two different permissions open).
 * @param state The session's permission state.
 * @param codes The accepted permission codes.
 * @returns `allowed` when any code is held; `loading` and `failed` pass through; otherwise `denied`.
 */
export function answerAnyPermission(state: PermissionState, codes: readonly string[]): PermissionAnswer {
  if (state.status === 'loading') return 'loading';
  if (state.status === 'failed') return 'failed';
  return codes.some((c) => state.codes.includes(c)) ? 'allowed' : 'denied';
}

/**
 * Tells how the current permissions answer "any of these codes".
 * @param codes The accepted permission codes.
 * @returns The answer.
 */
export function useAnyPermissionAnswer(codes: readonly string[]): PermissionAnswer {
  return answerAnyPermission(usePermissionState(), codes);
}
