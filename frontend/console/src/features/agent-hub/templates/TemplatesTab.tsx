/**
 * File: TemplatesTab.tsx
 * Added 2026-11-19 (build-starter-agents). The Agent Hub's Templates tab: a gallery of the agent templates the platform ships.
 * Each card shows name, category, description, tool names, input and output summaries and a status badge. A Planned
 * template (its engines are not registered yet) says which engines are missing, in plain words, and its Use button is
 * disabled with that reason. Preview opens the template read only; Use opens the dialog that copies it as a Draft.
 * Users without `agents.manage` can browse and preview but see a disabled Use button with the reason.
 */
import { useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentTemplateSummary } from '@/shared/api/IAgentTemplateClient';
import { Button, EmptyState } from '@/shared/ui';
import { IconAgentHub } from '@/shared/ui/icons';
import { TONE_CLASSES } from '@/shared/ui/StatusBadgeRegistry';
import { HubLoadNotice } from '../HubParts';
import { useAgentHubAccess } from '../useAgentHubAccess';
import { useHubLoad } from '../useHubLoad';
import { plannedReason } from './templateErrors';
import { TemplatePreview } from './TemplatePreview';
import { UseTemplateDialog } from './UseTemplateDialog';

/**
 * Why a template's Use button is disabled, if it is.
 * @param t The template.
 * @param canUse Whether the user holds `agents.manage`.
 * @returns The reason text, or null when Use is enabled.
 */
export function useBlockedReason(t: AgentTemplateSummary, canUse: boolean): string | null {
  if (t.status === 'Planned') return plannedReason(t.missingEngines) || 'Planned: this template is not available yet.';
  if (!canUse) return 'Using a template needs the agents.manage permission. You can still preview it.';
  return null;
}

/** A labelled list of values inside a card. */
function Facts({ label, items }: { label: string; items: readonly string[] }) {
  return (
    <div className="text-xs">
      <dt className="font-medium text-ink-soft">{label}</dt>
      <dd className="text-ink-muted">{items.length === 0 ? 'None (model only)' : items.join(', ')}</dd>
    </div>
  );
}

/**
 * One template card.
 * @param props The template, whether the user may use it, and the two actions.
 * @returns A card with its facts, status badge, the reason Use is blocked (when it is), and the Preview and Use buttons.
 */
function TemplateCard({ template, canUse, onPreview, onUse }: { template: AgentTemplateSummary; canUse: boolean; onPreview(): void; onUse(): void }) {
  const blocked = useBlockedReason(template, canUse);
  const planned = template.status === 'Planned';
  const reasonId = `tpl-reason-${template.templateId}`;
  return (
    <li className="flex flex-col gap-2 rounded-md border border-line bg-surface p-3" aria-label={template.name}>
      <div className="flex items-start justify-between gap-2">
        <h3 className="text-sm font-semibold text-ink">{template.name}</h3>
        <span className={`inline-flex flex-none items-center rounded-sm px-2 py-0.5 text-xs font-medium ${TONE_CLASSES[planned ? 'neutral' : 'success']}`}>{template.status}</span>
      </div>
      <p className="text-xs text-ink-muted">{template.category}</p>
      <p className="text-sm text-ink-soft">{template.description}</p>
      <dl className="flex flex-col gap-1">
        <Facts label="Tools" items={template.toolNames} />
        <Facts label="Input" items={template.inputSummary} />
        <Facts label="Output" items={template.outputSummary} />
      </dl>
      {blocked && (
        <p id={reasonId} className="text-xs text-ink-soft">
          {blocked}
        </p>
      )}
      <div className="mt-auto flex flex-wrap items-center gap-2 pt-1">
        <Button size="sm" aria-label={`Preview ${template.name}`} aria-haspopup="dialog" onClick={onPreview}>
          Preview
        </Button>
        <Button size="sm" variant="primary" aria-label={`Use ${template.name}`} disabled={blocked !== null} aria-describedby={blocked ? reasonId : undefined} onClick={onUse}>
          Use template
        </Button>
      </div>
    </li>
  );
}

/**
 * The Templates tab.
 * @returns The gallery with its states, the preview drawer and the use dialog.
 * @remarks
 * Steps:
 * 1. Load the template list (loading, 403 note and error with Retry come from the shared notice).
 * 2. Render a card per template; Preview and Use set which template is open.
 * 3. Use is enabled only for an Available template and a holder of agents.manage.
 */
export function TemplatesTab() {
  const { agentTemplateClient } = useClients();
  const { canCreateAgent } = useAgentHubAccess();
  const { state, reload } = useHubLoad(() => agentTemplateClient.listTemplates(), [agentTemplateClient]);
  const [previewId, setPreviewId] = useState<string | null>(null);
  const [useId, setUseId] = useState<string | null>(null);
  const templates = state.status === 'ready' ? state.data : [];
  const byId = (id: string | null) => templates.find((t) => t.templateId === id) ?? null;
  const previewing = byId(previewId);
  const using = byId(useId);

  return (
    <section aria-label="Templates" className="flex flex-col gap-3">
      <p className="text-sm text-ink-soft">
        Starter agents the platform ships. Using one copies it into your tenant as a Draft that you own. Nothing is published until you and a second person publish it.
      </p>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="templates" onRetry={reload} />
      {state.status === 'ready' && templates.length === 0 && <EmptyState icon={<IconAgentHub size={28} />} title="No templates" description="This platform has no agent templates." />}
      {templates.length > 0 && (
        <ul className="grid grid-cols-1 gap-3 md:grid-cols-2 xl:grid-cols-3" aria-label="Agent templates">
          {templates.map((t) => (
            <TemplateCard key={t.templateId} template={t} canUse={canCreateAgent} onPreview={() => setPreviewId(t.templateId)} onUse={() => setUseId(t.templateId)} />
          ))}
        </ul>
      )}
      {previewing && (
        <TemplatePreview
          template={previewing}
          blockedReason={useBlockedReason(previewing, canCreateAgent)}
          onUse={() => {
            setPreviewId(null);
            setUseId(previewing.templateId);
          }}
          onClose={() => setPreviewId(null)}
        />
      )}
      {using && <UseTemplateDialog template={using} onClose={() => setUseId(null)} />}
    </section>
  );
}
