/**
 * File: CapabilitiesTab.tsx
 * Added 2026-12-02 (build-capabilities-17d). The "Capabilities and tools" tab of an agent version page. It shows, from the server's
 * capability list (`GET /api/v1/capability-types`), the capabilities this version may use as a table: capability, connection, the actions
 * allowed (actions that change data in bold with the warning colour, a turned-off action marked, a stored login named), with Edit and Remove
 * on a draft. A notice says "A second person must publish this version" when any allowed action changes data or a login is set. A
 * capability the platform cannot run yet is shown greyed out with the reason. Below the table the version's tools are listed; an
 * older style tool (one that runs against a connection a capability now covers) offers "Replace with a capability", which pre-fills the
 * Add a capability dialog and, when the person adds it, takes the tool off the DRAFT. Nothing here saves or publishes: edits go to the
 * page's working copy and are saved with Save draft, so a replace can be undone by leaving without saving.
 *
 * The component holds no capability name, action, description or read or write label: they all come from the list passed by the server.
 * Refusals from the last failed save are shown under the row they belong to, per field, and again beside the field when the row is edited.
 */
import { useMemo, useState } from 'react';
import type { ApiErrorItem } from '@/shared/api/errors';
import type { AgentCapability, CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { Alert, Button, Section } from '@/shared/ui';
import { HubLoadNotice } from '../HubParts';
import { AddCapabilityDialog, defaultOperations, type AddCapabilityMode } from './AddCapabilityDialog';
import { engineIcon, findOperation, isWriteOperation, refusalsFor, secondPersonReasons, secondPersonSentence, type CapabilityField } from './capabilityWords';
import { useCapabilityData, type ConnectionChoice } from './useCapabilityData';

/** A tool version pinned to the agent, named for the list. */
export interface PinnedTool {
  versionId: string;
  /** The tool's name and version, as the page words it. */
  label: string;
  /** The tool version, once read (decides whether it is an older style tool). */
  definition?: ToolVersionDefinition;
}

/** Props of {@link CapabilitiesTab}. */
export interface CapabilitiesTabProps {
  /** The working copy's declared capabilities. */
  capabilities: readonly AgentCapability[];
  /** Puts a changed list in the working copy (the page saves it with the draft). */
  onChange(next: AgentCapability[]): void;
  /** True when the version cannot be edited (published, archived, or no permission). */
  readOnly: boolean;
  /** The agent's project, for the stored logins the dialog offers. */
  agentProjectId: string | null;
  /** The tools pinned to the working copy. */
  tools: readonly PinnedTool[];
  /** Replaces an older style tool: add this capability and take the tool off the draft, in ONE change. */
  onReplaceTool(toolVersionId: string, capability: AgentCapability): void;
  /** Problems the last failed save listed for the capabilities (their paths start with `capabilities[`). */
  serverErrors: readonly ApiErrorItem[];
}

/** What the dialog is open for, if anything. */
type DialogState = { mode: 'add' } | { mode: 'edit'; index: number } | { mode: 'replace'; tool: PinnedTool; initial: Partial<AgentCapability> };

/** The fields a row's refusal can be listed under, with their plain label. */
const FIELD_LABELS: Readonly<Record<CapabilityField, string>> = { capability: 'Capability', connection: 'Connection', operations: 'Actions', secureText: 'Sign in with', general: 'This capability' };

/**
 * Works out what an older style tool corresponds to.
 * @param tool The pinned tool.
 * @param types The capability list.
 * @param connections The connections with their engines.
 * @returns The capability type and connection the tool's connection maps to, or null when the tool is not an older style one (no connection, or no available capability for that connection's engine).
 */
export function olderStyleOf(tool: PinnedTool, types: readonly CapabilityType[], connections: readonly ConnectionChoice[]): { type: CapabilityType; connection: ConnectionChoice } | null {
  const connectionId = tool.definition?.connectionId;
  if (!connectionId) return null;
  const connection = connections.find((c) => c.connectionId.toLowerCase() === connectionId.toLowerCase());
  if (!connection?.engine) return null;
  const type = types.find((t) => t.isAvailable && t.requiresConnection && t.engine !== null && t.engine.toLowerCase() === connection.engine?.toLowerCase());
  return type ? { type, connection } : null;
}

/**
 * The tab.
 * @param props See {@link CapabilitiesTabProps}.
 * @returns The Capabilities card, the Tools card and the dialog when open.
 * @remarks
 * Steps:
 * 1. Load the capability list and the connections; until the list is read show its notice (loading, no permission, or a failure with Retry) instead of a table.
 * 2. Draw one row per declaration from the list: names, actions with their class, the connection by name, any stored login by name, and a reason when the capability is not available; under it any server refusals.
 * 3. Show the second-person notice from the list (a Write action or a login anywhere).
 * 4. Add opens the dialog (disabled when nothing is left to add); Edit opens it for that row; Remove drops the row from the working copy.
 * 5. List the pinned tools; for an older style tool offer Replace, which opens the dialog pre-filled from the tool's connection (and its action when the list has one of that key). Saving the dialog hands the capability and the tool to the page in one call; nothing is saved or published here.
 */
export function CapabilitiesTab({ capabilities, onChange, readOnly, agentProjectId, tools, onReplaceTool, serverErrors }: CapabilitiesTabProps) {
  const data = useCapabilityData();
  const [dialog, setDialog] = useState<DialogState | null>(null);
  const types = data.types.status === 'ready' ? data.types.data : [];
  const connections = data.connections.items;
  const reasons = useMemo(() => secondPersonReasons(capabilities, types), [capabilities, types]);
  const sentence = secondPersonSentence(reasons);
  const canAddAny = types.some((t) => t.isAvailable && !capabilities.some((c) => c.capabilityKey === t.key));
  const connectionName = (c: AgentCapability): string => {
    const type = types.find((t) => t.key === c.capabilityKey);
    if (type && !type.requiresConnection) return 'No connection';
    if (!c.connectionId) return 'No connection chosen';
    const found = connections.find((x) => x.connectionId.toLowerCase() === c.connectionId?.toLowerCase());
    return found?.name ?? (data.connections.readable ? 'A connection that is no longer available' : 'A connection you cannot see');
  };

  /** Replaces the declaration at an index. */
  const replaceAt = (index: number, next: AgentCapability) => onChange(capabilities.map((c, i) => (i === index ? next : c)));

  /** Handles the dialog's finished declaration according to how it was opened. */
  function finish(next: AgentCapability) {
    if (!dialog) return;
    if (dialog.mode === 'add') onChange([...capabilities, next]);
    else if (dialog.mode === 'edit') replaceAt(dialog.index, next);
    else onReplaceTool(dialog.tool.versionId, next);
    setDialog(null);
  }

  /** Opens the replace helper for an older style tool. */
  function startReplace(tool: PinnedTool) {
    const match = olderStyleOf(tool, types, connections);
    if (!match) return;
    const toolOperation = tool.definition?.definitionOperationKey ?? tool.definition?.connectorOperationKey ?? null;
    const picked = new Set(defaultOperations(match.type));
    const fromTool = toolOperation ? findOperation(match.type, toolOperation) : undefined;
    if (fromTool?.isEnabled) picked.add(fromTool.key);
    setDialog({ mode: 'replace', tool, initial: { capabilityKey: match.type.key, connectionId: match.connection.connectionId, allowedOperations: match.type.operations.filter((o) => picked.has(o.key)).map((o) => o.key) } });
  }

  const editing = dialog?.mode === 'edit' ? dialog.index : null;
  const dialogMode: AddCapabilityMode | null = dialog ? dialog.mode : null;
  const dialogInitial = dialog?.mode === 'edit' ? capabilities[dialog.index] : dialog?.mode === 'replace' ? dialog.initial : undefined;
  const dialogRefusals = editing !== null ? refusalsFor(serverErrors, editing) : undefined;

  return (
    <>
      <Section
        title="Capabilities"
        description="What this agent may use, on one fixed connection each. You choose the connection and the actions here; the agent cannot pick another."
        headingLevel={2}
        actions={
          !readOnly && data.types.status === 'ready' ? (
            <Button variant="primary" size="sm" disabled={!canAddAny} onClick={() => setDialog({ mode: 'add' })} title={canAddAny ? undefined : 'Every available capability is already added'}>
              Add capability
            </Button>
          ) : undefined
        }
      >
        <HubLoadNotice loading={data.types.status === 'loading'} error={data.types.status === 'error' ? data.types.error : null} noun="the capability list" onRetry={data.reloadTypes} />
        {data.types.status === 'ready' && capabilities.length === 0 && <p className="text-sm text-ink-soft">No capabilities yet. This agent can only use its tools.</p>}
        {data.types.status === 'ready' && capabilities.length > 0 && (
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table" data-testid="capabilities-table">
              <caption className="sr-only">Capabilities this version may use</caption>
              <thead>
                <tr>
                  <th scope="col">Capability</th>
                  <th scope="col">Connection</th>
                  <th scope="col">Actions</th>
                  <th scope="col">
                    <span className="sr-only">Change</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {capabilities.map((cap, index) => (
                  <CapabilityRows
                    key={cap.capabilityKey}
                    cap={cap}
                    type={types.find((t) => t.key === cap.capabilityKey)}
                    connection={connectionName(cap)}
                    readOnly={readOnly}
                    errors={refusalsFor(serverErrors, index)}
                    onEdit={() => setDialog({ mode: 'edit', index })}
                    onRemove={() => onChange(capabilities.filter((_, i) => i !== index))}
                  />
                ))}
              </tbody>
            </table>
          </div>
        )}
        {sentence && (
          <Alert tone="warning">
            <span data-testid="second-person-notice">
              <strong>{sentence.lead}</strong> {sentence.rest}
            </span>
          </Alert>
        )}
      </Section>

      <Section title="Tools" description="The tools pinned to this version. Add or remove them on the Tools tab." headingLevel={2}>
        {tools.length === 0 ? (
          <p className="text-sm text-ink-soft">No tools on this version.</p>
        ) : (
          <ul className="flex flex-col gap-2" data-testid="capability-tools">
            {tools.map((tool) => {
              const older = data.types.status === 'ready' ? olderStyleOf(tool, types, connections) : null;
              return (
                <li key={tool.versionId} className="flex flex-wrap items-center gap-3 text-sm">
                  <span className="font-semibold text-ink">{tool.label}</span>
                  {older && <span className="rounded-full bg-surface-2 px-2 py-0.5 text-xs text-ink-soft">Older style</span>}
                  {older && !readOnly && (
                    <Button variant="ghost" size="sm" className="ml-auto" aria-label={`Replace ${tool.label} with a capability`} onClick={() => startReplace(tool)}>
                      Replace with a capability
                    </Button>
                  )}
                </li>
              );
            })}
          </ul>
        )}
      </Section>

      {dialog && dialogMode && data.types.status === 'ready' && (
        <AddCapabilityDialog
          mode={dialogMode}
          types={types}
          connections={connections}
          connectionsReadable={data.connections.readable}
          others={editing !== null ? capabilities.filter((_, i) => i !== editing) : capabilities}
          initial={dialogInitial}
          agentProjectId={agentProjectId}
          replacingToolLabel={dialog.mode === 'replace' ? dialog.tool.label : undefined}
          refusals={dialogRefusals}
          onSave={finish}
          onClose={() => setDialog(null)}
        />
      )}
    </>
  );
}

/**
 * One capability's table row, plus a row under it for any refusals.
 * @param props The declaration, its type from the list (undefined when the list does not know it), the connection's name, and the row's callbacks and refusals.
 * @returns One or two table rows.
 */
function CapabilityRows({ cap, type, connection, readOnly, errors, onEdit, onRemove }: { cap: AgentCapability; type: CapabilityType | undefined; connection: string; readOnly: boolean; errors: Record<CapabilityField, string[]>; onEdit(): void; onRemove(): void }) {
  const Icon = engineIcon(type?.engine);
  const name = type?.name ?? 'Unknown capability';
  const unavailable = type === undefined || !type.isAvailable;
  const muted = unavailable ? 'text-ink-muted' : '';
  const reads = cap.allowedOperations.filter((k) => !isWriteOperation(findOperation(type, k)));
  const writes = cap.allowedOperations.filter((k) => isWriteOperation(findOperation(type, k)));
  const label = (key: string) => {
    const op = findOperation(type, key);
    return `${op?.name ?? key}${op && !op.isEnabled ? ' (turned off)' : ''}`;
  };
  const problems = (Object.keys(errors) as CapabilityField[]).filter((f) => errors[f].length > 0);
  return (
    <>
      <tr data-testid={`capability-row-${cap.capabilityKey}`} data-unavailable={unavailable ? 'true' : undefined}>
        <td className={`font-semibold ${muted}`}>
          <span className="inline-flex items-center gap-2">
            <Icon size={16} />
            {name}
          </span>
          {unavailable && (
            <span className="block text-xs font-normal text-ink-soft" data-testid="unavailable-reason">
              {type === undefined ? 'The platform does not offer this capability.' : 'Not available on this platform yet, so it cannot be published.'}
            </span>
          )}
        </td>
        <td className={muted}>{connection}</td>
        <td className={muted}>
          {reads.map((k) => label(k)).join(', ')}
          {reads.length > 0 && writes.length > 0 && ' · '}
          {writes.length > 0 && (
            <strong className="text-warning" data-testid="write-actions">
              {writes.map((k) => label(k)).join(', ')}
            </strong>
          )}
          {cap.secureTextAssetName ? ` · Sign in with "${cap.secureTextAssetName}"` : ''}
        </td>
        <td className="text-right whitespace-nowrap">
          {!readOnly && (
            <>
              {type?.requiresConnection === true && type.isAvailable && (
                <Button variant="ghost" size="sm" aria-label={`Edit ${name}`} onClick={onEdit}>
                  Edit
                </Button>
              )}
              <Button variant="danger-text" size="sm" aria-label={`Remove ${name}`} onClick={onRemove}>
                Remove
              </Button>
            </>
          )}
        </td>
      </tr>
      {problems.length > 0 && (
        <tr>
          <td colSpan={4} className="bg-danger-tint">
            <ul role="alert" className="list-disc pl-5 text-sm text-danger" data-testid={`capability-errors-${cap.capabilityKey}`}>
              {problems.flatMap((f) => errors[f].map((m) => <li key={`${f}-${m}`}>{`${FIELD_LABELS[f]}: ${m}`}</li>))}
            </ul>
          </td>
        </tr>
      )}
    </>
  );
}
