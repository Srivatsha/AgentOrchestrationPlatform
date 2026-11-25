/**
 * File: TemplatePreview.tsx
 * Added 2026-11-19 (build-starter-agents). The read-only preview of one agent template, in the shared right-hand drawer:
 * purpose, instructions, input and output schemas, limits and the starter tools. Nothing here is editable; copying
 * the template (and then editing the copy) is the Use dialog's job. A Planned template has no output schema yet.
 * Updated 2026-11-25 (build-starter-agents phase 2): a connection template says which connections it needs, and a template with
 * an example input shows it as formatted JSON.
 */
import { useClients } from '@/shared/api/ClientProvider';
import type { AgentTemplateConnectionTools, AgentTemplateSummary } from '@/shared/api/IAgentTemplateClient';
import { Button, CodeBlock } from '@/shared/ui';
import { DetailsDrawer } from '../catalog/DetailsDrawer';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';

/**
 * Pretty-prints a JSON text.
 * @param json The JSON text.
 * @returns The indented text, or the input unchanged when it is not valid JSON.
 */
function pretty(json: string): string {
  try {
    return JSON.stringify(JSON.parse(json), null, 2);
  } catch {
    return json;
  }
}

/**
 * Words what a template needs from the caller's connections.
 * @param c The template's connection needs.
 * @returns For example "Needs connections: Relational, 1 to 5" or "Needs connections: Browser, exactly 1".
 */
export function connectionNeedText(c: AgentTemplateConnectionTools): string {
  const range = c.minConnections === c.maxConnections ? `exactly ${c.minConnections}` : `${c.minConnections} to ${c.maxConnections}`;
  return `Needs connections: ${c.engine}, ${range}`;
}

/**
 * The preview drawer.
 * @param props The summary (for the title), why Use is blocked (null when allowed), and the callbacks.
 * @returns A drawer that loads and shows the template in full.
 * @remarks Steps: read the template once; show purpose, the connections it needs, the example input (when it has one), instructions, schemas, limits and tools; end with the Use button, disabled with its reason.
 */
export function TemplatePreview({ template, blockedReason, onUse, onClose }: { template: AgentTemplateSummary; blockedReason: string | null; onUse(): void; onClose(): void }) {
  const { agentTemplateClient } = useClients();
  const { state, reload } = useHubLoad(() => agentTemplateClient.getTemplate(template.templateId), [agentTemplateClient, template.templateId]);
  const d = state.status === 'ready' ? state.data : null;
  return (
    <DetailsDrawer title={`${template.name} template`} onClose={onClose}>
      <div className="flex flex-col gap-4">
        <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="this template" onRetry={reload} />
        {d && (
          <>
            <section aria-label="Purpose">
              <h3 className="text-sm font-semibold text-ink">Purpose</h3>
              <p className="text-sm text-ink-soft">{d.purpose}</p>
            </section>
            {d.summary.connectionTools && (
              <section aria-label="Connections needed">
                <h3 className="text-sm font-semibold text-ink">Connections</h3>
                <p className="text-sm text-ink-soft">{connectionNeedText(d.summary.connectionTools)}</p>
              </section>
            )}
            <section aria-label="Instructions">
              <h3 className="text-sm font-semibold text-ink">Instructions</h3>
              <pre className="whitespace-pre-wrap rounded-md border border-line bg-surface-2 p-2 text-xs text-ink-soft">{d.instructions}</pre>
            </section>
            <section aria-label="Input schema">
              <h3 className="text-sm font-semibold text-ink">Input schema</h3>
              <CodeBlock code={pretty(d.inputSchemaJson)} language="json" label="Input schema" />
            </section>
            {d.exampleInputJson && (
              <section aria-label="Example input">
                <h3 className="text-sm font-semibold text-ink">Example input</h3>
                <CodeBlock code={pretty(d.exampleInputJson)} language="json" label="Example input" />
              </section>
            )}
            <section aria-label="Output schema">
              <h3 className="text-sm font-semibold text-ink">Output schema</h3>
              {d.outputSchemaJson ? <CodeBlock code={pretty(d.outputSchemaJson)} language="json" label="Output schema" /> : <p className="text-sm text-ink-muted">Not available while the template is Planned.</p>}
            </section>
            <section aria-label="Limits">
              <h3 className="text-sm font-semibold text-ink">Limits</h3>
              <ul className="text-sm text-ink-soft">
                <li>{`Max iterations: ${d.limits.maxIterations}`}</li>
                <li>{`Max context tokens: ${d.limits.maxContextTokens}`}</li>
                <li>{`Tool calls per response: ${d.limits.maxToolCallsPerResponse}`}</li>
                <li>{`Tool calls per run step: ${d.limits.maxToolCallsPerNode}`}</li>
              </ul>
            </section>
            <section aria-label="Tools">
              <h3 className="text-sm font-semibold text-ink">Tools</h3>
              {d.tools.length === 0 ? (
                <p className="text-sm text-ink-muted">None. This template uses the model only.</p>
              ) : (
                <ul className="flex flex-col gap-2">
                  {d.tools.map((t) => (
                    <li key={t.toolName} className="rounded-md border border-line p-2 text-sm">
                      <span className="font-medium text-ink">{t.toolName}</span>
                      <span className="ml-2 text-xs text-ink-muted">{`${t.connectorType} / ${t.operationKey} / ${t.sideEffect}`}</span>
                      <p className="text-xs text-ink-soft">{t.description}</p>
                    </li>
                  ))}
                </ul>
              )}
            </section>
          </>
        )}
        <div className="flex flex-col items-end gap-1">
          {blockedReason && <p className="text-xs text-ink-soft">{blockedReason}</p>}
          <Button variant="primary" disabled={blockedReason !== null} onClick={onUse}>
            Use template
          </Button>
        </div>
      </div>
    </DetailsDrawer>
  );
}
