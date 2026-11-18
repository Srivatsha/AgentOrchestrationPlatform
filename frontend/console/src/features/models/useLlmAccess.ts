/**
 * File: useLlmAccess.ts
 * Added 2026-11-12 (build-llm-provider-settings). What the signed-in user may do with LLM settings, in one
 * place. `llm.settings.manage` is held by Admins (tenant models and default keys) and Project Owners (their
 * project's keys); the server's tenant-wide endpoints additionally require a tenant Admin, who is the holder
 * of `personas.manage`. UX only: the server re-checks every call and its 403 is shown as a read-only state.
 */
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';

/** The three answers the LLM screens ask. */
export interface LlmAccess {
  /** May manage LLM settings at all (project keys for one's own projects, or tenant settings for an Admin). */
  readonly canManage: boolean;
  /** May change tenant-wide routing, settings and default keys: needs `llm.settings.manage` and Admin (`personas.manage`). */
  readonly canManageTenant: boolean;
  /** May read the usage report. */
  readonly canViewUsage: boolean;
}

/**
 * Reads the LLM-related permissions of the signed-in user.
 * @returns The access flags (all false while permissions load or after a failed lookup).
 * @remarks
 * Steps:
 * 1. Ask the single permission rule for `llm.settings.manage`, `personas.manage` and `usage.view`.
 * 2. Tenant-wide control needs both of the first two.
 */
export function useLlmAccess(): LlmAccess {
  const manage = useHasPermission(PERMISSIONS.llmSettingsManage);
  const admin = useHasPermission(PERMISSIONS.personasManage);
  const usage = useHasPermission(PERMISSIONS.usageView);
  return { canManage: manage, canManageTenant: manage && admin, canViewUsage: usage };
}
