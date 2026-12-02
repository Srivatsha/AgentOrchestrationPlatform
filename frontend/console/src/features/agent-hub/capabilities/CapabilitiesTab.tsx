/**
 * File: CapabilitiesTab.tsx
 * Added 2026-12-02 (build-capabilities-17d); reshaped in review revision 1 into the agent page's ONE "Tools" tab. It shows ONE list of everything the
 * agent version may use: connections (the types the server's list `GET /api/v1/capability-types` offers) as rows such as
 * "SQL on DemoLab ERP · Read a table, Approved query", and single tools (REST API tools and older agents' tools) as rows such as
 * "demolaberp_read_invoices v1 · single tool". Actions that change data are bold in the warning colour and end "(changes data)"; a turned-off
 * action is marked; a stored login is named; a connection the platform cannot run yet is greyed out with the reason. ONE Add button asks
 * "What should this agent use?" with two choices: a connection (the Add a connection dialog) or a REST API tool (the Published, non-archived
 * tool versions the page passes in). An older style tool offers "Replace with a connection", which pre-fills the dialog and, when added, takes the tool off the DRAFT.
 * Nothing here saves or publishes: edits go to the page's working copy and are saved with Save draft.
 *
 * The component holds no capability name, action, description or read or write label: they all come from the list passed by the server.
 * Refusals from the last failed save are shown under the row they belong to, per field, and again beside the field when the row is edited.
 */
import { useMemo, useState } from 'react';
import type { ApiErrorItem } from '@/shared/api/errors';
import type { AgentCapability, CapabilityType } from '@/shared/api/ICapabilityTypesClient';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';
import { Alert, Button, Section } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { HubLoadNotice } from '../HubParts';
import { AddCapabilityDialog, defaultOperations, type AddCapabilityMode } from './AddCapabilityDialog';
import { engineIcon, findOperation, isWriteOperation, joinNames, refusalsFor, secondPersonReasons, secondPersonSentence, type CapabilityField } from './capabilityWords';
import { useCapabilityData, type ConnectionChoice } from './useCapabilityData';

/** A tool version pinned to the agent, named for the list. */
export interface PinnedTool {
  versionId: string;
  /** The tool's name and version, as the page words it. */
  label: string;
  /** The tool version, once read (decides whether it is an older style tool). */
  definition?: ToolVersionDefinition;
  /** Plain warnings for the row (not Published, archived). */
  notices?: readonly string[];
}

/** A Published, non-archived tool version the person may add. */
export interface AddableTool {
  versionId: string;
  /** The tool's name and version, as the page words it. */
  label: string;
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
  /** The Published, non-archived tool versions that can still be added. */
  addableTools: readonly AddableTool[];
  /** Pins a tool version to the working copy. */
  onAddTool(toolVersionId: string): void;
  /** Takes a tool version off the working copy. */
  onRemoveTool(toolVersionId: string): void;
  /** Replaces an older style tool: add this capability and take the tool off the draft, in ONE change. */
  onReplaceTool(toolVersionId: string, capability: AgentCapability): void;
  /** Problems the last failed save listed for the capabilities (their paths start with `capabilities[`). */
  serverErrors: readonly ApiErrorItem[];
}

/** What the dialog is open for, if anything. */
type DialogState = { mode: 'add' } | { mode: 'edit'; index: number } | { mode: 'replace'; tool: PinnedTool; initial: Partial<AgentCapability> };

/** The fields a row's refusal can be listed under, with their plain label. */
const FIELD_LABELS: Readonly<Record<CapabilityField, string>> = { capability: 'Type', connection: 'Connection', operations: 'Actions', secureText: 'Sign in with', general: 'This row' };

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
 * @returns The one Tools card (a single list), the Add chooser and the connection dialog when open.
 * @remarks
 * Steps:
 * 1. Load the capability list and the connections; until the list is read show its notice (loading, no permission, or a failure with Retry) instead of the connection rows. Tool rows never wait for it.
 * 2. Draw one row per connection: name, "on" the connection's name, the allowed actions (writes bold and marked "changes data"), any stored login, a reason when not available; under it any server refusals.
 * 3. Draw one row per single tool: "name vN · single tool", its notices, Remove, and Replace for an older style one.
 * 4. Show the second-person notice from the list (a Write action or a login anywhere).
 * 5. Add opens the chooser; the connection choice opens the dialog; the tool choice shows the Published tool versions. Edit and Remove change the working copy only.
 * 6. Replace opens the dialog pre-filled from the tool's connection (and its action when the list has one of that key). Saving it hands the connection and the tool to the page in one call; nothing is saved or published here.
 */
export function CapabilitiesTab({ capabilities, onChange, readOnly, agentProjectId, tools, addableTools, onAddTool, onRemoveTool, onReplaceTool, serverErrors }: CapabilitiesTabProps) {
  const data = useCapabilityData();
  const [dialog, setDialog] = useState<DialogState | null>(null);
  const [chooser, setChooser] = useState<'closed' | 'choose' | 'tool'>('closed');
  const types = data.types.status === 'ready' ? data.types.data : [];
  const connections = data.connections.items;
  const reasons = useMemo(() => secondPersonReasons(capabilities, types), [capabilities, types]);
  const sentence = secondPersonSentence(reasons);
  const addableTypes = types.filter((t) => t.isAvailable && !capabilities.some((c) => c.capabilityKey === t.key));
  const canAddConnection = addableTypes.length > 0;
  const connectionName = (c: AgentCapability): string | null => {
    const type = types.find((t) => t.key === c.capabilityKey);
    if (type && !type.requiresConnection) return null;
    if (!c.connectionId) return 'no connection chosen';
    const found = connections.find((x) => x.connectionId.toLowerCase() === c.connectionId?.toLowerCase());
    return found?.name ?? (data.connections.readable ? 'a connection that is no longer available' : 'a connection you cannot see');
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
  const typesReady = data.types.status === 'ready';
  const empty = capabilities.length === 0 && tools.length === 0;

  return (
    <>
      <Section
        title="Tools"
        description="Everything this agent may use. A connection is used on one fixed connection, chosen here; the agent cannot pick another. A single tool is pinned at the version shown."
        headingLevel={2}
        actions={
          !readOnly ? (
            <Button variant="primary" size="sm" onClick={() => setChooser('choose')}>
              Add
            </Button>
          ) : undefined
        }
      >
        <HubLoadNotice loading={data.types.status === 'loading'} error={data.types.status === 'error' ? data.types.error : null} noun="the list of connection types" onRetry={data.reloadTypes} />
        {empty && typesReady && <p className="text-sm text-ink-soft">Nothing yet. The agent can only reply with text.</p>}
        {(capabilities.length > 0 && typesReady) || tools.length > 0 ? (
          <ul className="flex flex-col gap-1" data-testid="tools-list">
            {typesReady &&
              capabilities.map((cap, index) => (
                <CapabilityRow
                  key={`cap-${cap.capabilityKey}`}
                  cap={cap}
                  type={types.find((t) => t.key === cap.capabilityKey)}
                  connection={connectionName(cap)}
                  readOnly={readOnly}
                  errors={refusalsFor(serverErrors, index)}
                  onEdit={() => setDialog({ mode: 'edit', index })}
                  onRemove={() => onChange(capabilities.filter((_, i) => i !== index))}
                />
              ))}
            {tools.map((tool) => {
              const older = typesReady ? olderStyleOf(tool, types, connections) : null;
              return (
                <li key={`tool-${tool.versionId}`} data-testid={`tool-row-${tool.versionId}`} className="flex flex-wrap items-center gap-2 rounded-sm border border-line bg-surface px-2 py-1 text-sm">
                  <span>
                    <span className="font-semibold text-ink">{tool.label}</span>
                    <span className="text-ink-soft">{' · single tool'}</span>
                    {(tool.notices ?? []).map((n) => (
                      <span key={n} className="ml-2 text-xs text-warning">
                        {n}
                      </span>
                    ))}
                  </span>
                  {!readOnly && (
                    <span className="ml-auto whitespace-nowrap">
                      {older && (
                        <Button variant="ghost" size="sm" aria-label={`Replace ${tool.label} with a connection`} title="Use the connection directly instead of this single tool" onClick={() => startReplace(tool)}>
                          Replace with a connection
                        </Button>
                      )}
                      <Button variant="danger-text" size="sm" aria-label={`Remove ${tool.label}`} onClick={() => onRemoveTool(tool.versionId)}>
                        Remove
                      </Button>
                    </span>
                  )}
                </li>
              );
            })}
          </ul>
        ) : null}
        {sentence && (
          <Alert tone="warning">
            <span data-testid="second-person-notice">
              <strong>{sentence.lead}</strong> {sentence.rest}
            </span>
          </Alert>
        )}
      </Section>

      {chooser !== 'closed' && (
        <AddChooser
          step={chooser}
          canAddConnection={typesReady && canAddConnection}
          connectionHint={!typesReady ? 'The list of connection types is not available.' : canAddConnection ? `${joinNames(addableTypes.map((t) => t.name))}. You choose the connection and what the agent may do.` : 'Every connection type available is already added.'}
          addableTools={addableTools}
          onConnection={() => {
            setChooser('closed');
            setDialog({ mode: 'add' });
          }}
          onToolStep={() => setChooser('tool')}
          onPickTool={(id) => {
            onAddTool(id);
            setChooser('closed');
          }}
          onClose={() => setChooser('closed')}
        />
      )}

      {dialog && dialogMode && typesReady && (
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
 * The Add chooser: what should this agent use, a connection or a REST API tool.
 * @param props The step, what each choice allows, the addable tool versions and the callbacks.
 * @returns A dialog (focus moves in and returns on close) with two choices, or the Published tool picker.
 */
function AddChooser({ step, canAddConnection, connectionHint, addableTools, onConnection, onToolStep, onPickTool, onClose }: { step: 'choose' | 'tool'; canAddConnection: boolean; connectionHint: string; addableTools: readonly AddableTool[]; onConnection(): void; onToolStep(): void; onPickTool(versionId: string): void; onClose(): void }) {
  return (
    <Dialog title="What should this agent use?" onClose={onClose} widthClass="max-w-md">
      {step === 'choose' ? (
        <div className="flex flex-col gap-3">
          <button type="button" className="rounded-md border border-line bg-surface p-3 text-left hover:bg-surface-2 disabled:opacity-60" disabled={!canAddConnection} onClick={onConnection}>
            <span className="block font-semibold text-ink">A connection</span>
            <span className="block text-sm text-ink-soft">{connectionHint}</span>
          </button>
          <button type="button" className="rounded-md border border-line bg-surface p-3 text-left hover:bg-surface-2" onClick={onToolStep}>
            <span className="block font-semibold text-ink">A REST API tool</span>
            <span className="block text-sm text-ink-soft">A single tool pinned at a Published version.</span>
          </button>
        </div>
      ) : (
        <div className="max-w-md">
          <label className="field-label" htmlFor="agent-add-tool">
            Add a tool
          </label>
          <select
            id="agent-add-tool"
            className="field-input"
            value=""
            onChange={(e) => {
              if (e.target.value) onPickTool(e.target.value);
            }}
          >
            <option value="">{addableTools.length === 0 ? 'No more Published tools to add' : 'Choose a Published tool version'}</option>
            {addableTools.map((t) => (
              <option key={t.versionId} value={t.versionId}>
                {t.label}
              </option>
            ))}
          </select>
          <p className="field-hint">Only Published versions of tools that are not archived are offered.</p>
        </div>
      )}
    </Dialog>
  );
}

/**
 * One connection's row in the list, plus any refusals under it.
 * @param props The declaration, its type from the list (undefined when the list does not know it), the connection's name (null when it needs none), and the row's callbacks and refusals.
 * @returns One list item.
 */
function CapabilityRow({ cap, type, connection, readOnly, errors, onEdit, onRemove }: { cap: AgentCapability; type: CapabilityType | undefined; connection: string | null; readOnly: boolean; errors: Record<CapabilityField, string[]>; onEdit(): void; onRemove(): void }) {
  const Icon = engineIcon(type?.engine);
  const name = type?.name ?? 'Unknown connection type';
  const unavailable = type === undefined || !type.isAvailable;
  const muted = unavailable ? 'text-ink-muted' : '';
  const reads = cap.allowedOperations.filter((k) => !isWriteOperation(findOperation(type, k)));
  const writes = cap.allowedOperations.filter((k) => isWriteOperation(findOperation(type, k)));
  const label = (key: string, write: boolean) => {
    const op = findOperation(type, key);
    return `${op?.name ?? key}${op && !op.isEnabled ? ' (turned off)' : ''}${write ? ' (changes data)' : ''}`;
  };
  const problems = (Object.keys(errors) as CapabilityField[]).filter((f) => errors[f].length > 0);
  return (
    <li data-testid={`capability-row-${cap.capabilityKey}`} data-unavailable={unavailable ? 'true' : undefined} className="rounded-sm border border-line bg-surface px-2 py-1 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <span className={muted}>
          <span className="inline-flex items-center gap-2 align-middle">
            <Icon size={16} />
            <span className="font-semibold">{name}</span>
          </span>
          {connection ? ` on ${connection}` : ''}
          {' · '}
          {reads.map((k) => label(k, false)).join(', ')}
          {reads.length > 0 && writes.length > 0 && ', '}
          {writes.length > 0 && (
            <strong className="text-warning" data-testid="write-actions">
              {writes.map((k) => label(k, true)).join(', ')}
            </strong>
          )}
          {cap.secureTextAssetName ? ` · Sign in with "${cap.secureTextAssetName}"` : ''}
        </span>
        {!readOnly && (
          <span className="ml-auto whitespace-nowrap">
            {type?.requiresConnection === true && type.isAvailable && (
              <Button variant="ghost" size="sm" aria-label={`Edit ${name}`} onClick={onEdit}>
                Edit
              </Button>
            )}
            <Button variant="danger-text" size="sm" aria-label={`Remove ${name}`} onClick={onRemove}>
              Remove
            </Button>
          </span>
        )}
      </div>
      {unavailable && (
        <p className="text-xs text-ink-soft" data-testid="unavailable-reason">
          {type === undefined ? 'The platform does not offer this connection type.' : 'Not available on this platform yet, so it cannot be published.'}
        </p>
      )}
      {problems.length > 0 && (
        <ul role="alert" className="mt-1 list-disc bg-danger-tint pl-5 text-sm text-danger" data-testid={`capability-errors-${cap.capabilityKey}`}>
          {problems.flatMap((f) => errors[f].map((m) => <li key={`${f}-${m}`}>{`${FIELD_LABELS[f]}: ${m}`}</li>))}
        </ul>
      )}
    </li>
  );
}
