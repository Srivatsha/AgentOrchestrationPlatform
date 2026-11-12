/**
 * File: ProjectAiKeysTab.tsx
 * Added 2026-11-12 (build-llm-provider-settings). The project detail page's "AI keys" tab: this project's own
 * provider keys (write-only). Calls from this project's workflows and Studio chat use these keys; with none the
 * tenant default is used, or the call is refused when the tenant requires project keys.
 */
import { ProviderKeysPanel } from './ProviderKeysPanel';
import { useLlmAccess } from './useLlmAccess';

/**
 * The AI keys tab for one project.
 * @param props The project whose keys are shown.
 * @remarks
 * Steps:
 * 1. Ask whether the user holds `llm.settings.manage`; the panel is read-only without it and shows a clear note on a 403.
 * 2. Render the shared key panel in project scope.
 */
export function ProjectAiKeysTab({ projectId }: { projectId: string }) {
  const { canManage } = useLlmAccess();
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm text-ink-soft">
        Calls made for this project use these keys, so usage is billed and counted per project. If a provider has no key here, the tenant default key is used, unless your tenant requires project keys.
      </p>
      <ProviderKeysPanel scope={{ kind: 'project', projectId }} canChange={canManage} />
    </div>
  );
}
