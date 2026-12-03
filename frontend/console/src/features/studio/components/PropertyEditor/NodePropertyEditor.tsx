// File: NodePropertyEditor.tsx
// Renders a real, editable form for one selected node, generated from its INodeTypeDefinition's
// own getPropertySchema() - never a node-type-specific switch statement (the same OCP seam the
// node type registry itself guarantees: a new node type's property form appears automatically the
// moment its own INodeTypeDefinition is registered, with zero changes to this file).
// Updated 2026-11-08 (build-console-design-system): Delete node is the inline danger Button.
// Updated 2026-11-15 (build-connector-operations-catalog): a definition with `connector` / `connectorOperation` picker
// properties (toolkit.http) gets the connector -> operation -> fields section above its other fields, and a property the
// definition says does not apply to the node as configured (isPropertyApplicable) is hidden, never cleared.
// Updated 2026-12-02 (build-router-step): the `routerLines` and `routerFallback` picker hints render the Router's lines editor and fallback chooser (RouterLinesEditor).
// Updated 2026-11-18 (build-run-tool-step): the `tool`, `toolVersion` and `toolArguments` picker hints render the tool.run
// tool pin picker and its generated Arguments fields (ToolPinPicker, ToolArgumentsEditor) when a tool catalog is supplied.

import { Button } from '@/shared/ui';
import { useRef, type ChangeEvent } from 'react';
import type { IAgentCatalogClient } from '@/shared/api/IAgentCatalogClient';
import type { IToolCatalogClient } from '@/shared/api/IToolCatalogClient';
import type { ITablePreviewClient } from '@/shared/api/ITablePreviewClient';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import { SchemaEditor } from '@/shared/schema/SchemaEditor';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { findBindingReferences } from '../../domain/dataMapping/bindingSyntax';
import { parseMapping } from '../../domain/dataMapping/transformMapping';
import { AGENT_VERSION_ID_KEY } from '../../domain/nodeTypes/agentInvokeNodeType';
import { validateNodeBindings } from '../../domain/dataMapping/validateBindings';
import type { INodeTypeDefinition } from '../../domain/nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../../domain/types';
import { AgentInputEditor } from './AgentInputEditor';
import { AgentPinPicker } from './AgentPinPicker';
import { CanUseList } from './CanUseList';
import type { CapabilityUseModel } from '../../domain/validation/capabilityLinks';
import { BindingPicker } from './BindingPicker';
import { CalculateEditor } from './CalculateEditor';
import { ConnectorOperationPicker } from './ConnectorOperationPicker';
import { DecisionCompareEditor } from './DecisionCompareEditor';
import { EmailSendEditor } from './EmailSendEditor';
import { FieldsMappingEditor } from './FieldsMappingEditor';
import { ReadTableEditor } from './ReadTableEditor';
import { RouterFallbackPicker, RouterLinesEditor } from './RouterLinesEditor';
import { ReportingFieldsEditor } from './ReportingFieldsEditor';
import { WorkQueuePicker } from './WorkQueuePicker';
import type { IQueueClient } from '@/shared/api/IQueueClient';
import { ToolArgumentsEditor } from './ToolArgumentsEditor';
import { ToolPinPicker } from './ToolPinPicker';

/** Props for the property editor. */
export interface NodePropertyEditorProps {
  readonly node: GraphNode;
  readonly definition: INodeTypeDefinition | undefined;
  readonly isStart: boolean;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly onDisplayNameChange: (value: string) => void;
  readonly onSetAsStart: () => void;
  readonly onDelete: () => void;
  /**
   * The whole graph and node-type registry, which the insert-binding picker and the binding checks
   * need to know what this node can legitimately reference. Optional so the editor still works
   * (without a picker) wherever they are not available.
   */
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  /** Assets visible to the workflow (its project's plus tenant-level); undefined while unknown. */
  readonly assets?: readonly AssetSummary[];
  /** Read-only agent catalog for properties declared with a `picker`; without it those render as plain text boxes. */
  readonly agentCatalog?: IAgentCatalogClient;
  /** Read-only tool catalog for tool.run's pickers and generated argument fields; without it those render as plain text boxes. */
  readonly toolCatalog?: IToolCatalogClient;
  /** Reads a pinned connector definition version's manifest text (for a Run tool step's Output line). */
  readonly readDefinitionManifest?: (definitionVersionId: string) => Promise<string>;
  /** The selected project, so the tool picker lists that project's tools plus tenant-wide ones. */
  readonly projectId?: string | null;
  /** The pinned agent versions' input and output schemas: typed binding paths, the typed input rows and type checks. Absent means schemas are not known. */
  readonly agentContracts?: AgentContracts;
  /** What each pinned agent version can use and whether the project has an approved link to each connection; drives the agent step's Can use list (build-capabilities-17d). */
  readonly capabilityUse?: CapabilityUseModel;
  /** The sample-file preview client for a Read table step; the preview panel shows only with this, a project and `canPreviewTable`. */
  readonly tablePreviewClient?: ITablePreviewClient;
  /** Whether the user may author workflows (the preview route needs `workflows.author`). */
  readonly canPreviewTable?: boolean;
  /** The work queue client for the work queue picker (Add to work queue, Read work queue items); without it the picker is a plain id box. */
  readonly queueClient?: IQueueClient;
  /** True when the workflow has a Queue trigger (its End step then offers a Result). Undefined means not known. */
  readonly hasQueueTrigger?: boolean;
}

/** What the data-flow helpers (picker, credential-scope chooser) need, bundled so EditableField's props stay small. */
interface DataFlowContext {
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly agentCatalog?: IAgentCatalogClient;
  readonly toolCatalog?: IToolCatalogClient;
  readonly readDefinitionManifest?: (definitionVersionId: string) => Promise<string>;
  readonly projectId?: string | null;
  readonly agentContracts?: AgentContracts;
  readonly tablePreviewClient?: ITablePreviewClient;
  readonly canPreviewTable?: boolean;
  readonly queueClient?: IQueueClient;
  /** Whether a property is locked right now, from the node type's isPropertyDisabled. */
  readonly isDisabled?: (node: GraphNode, key: string) => boolean;
}

/** One schema field + its key, as iterated by renderField/renderFieldGroup below. */
type SchemaEntry = readonly [string, ReturnType<INodeTypeDefinition['getPropertySchema']>[string]];

/**
 * Renders one editable field (label + enum `<select>`, text `<input>` or `<textarea>`, wired to the
 * node's current properties value) - factored out so the Input and Config sections below share
 * identical rendering, differing only in which properties they're handed.
 *
 * Data flow additions:
 *  - a `bindable` property gets an "Insert binding" picker (raw typing of {{...}} still works);
 *  - a `credentialScope` property gets a chooser of Credential assets that fills in the asset's
 *    scope NAME (a pointer) - the only place a credential asset can be selected, and never a secret.
 */
function EditableField({
  entry: [key, field],
  node,
  onPropertyChange,
  dataFlow,
}: {
  readonly entry: SchemaEntry;
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly dataFlow: DataFlowContext;
}) {
  const inputId = `prop-${node.nodeId}-${key}`;
  // Declared before any early return: whether a picker or typed editor takes over can change while the field stays mounted (a catalog read finishing), and hooks must run in the same order every render.
  const textRef = useRef<HTMLInputElement | HTMLTextAreaElement | null>(null);
  // Read table's options: the whole grouped form renders once, in place of the Format property; the other option properties render nothing on their own.
  if (field.picker === 'tableOption') return null;
  // The work queue steps' pickers and list editors, keyed on the schema hint like the others (build-queue-dispatch).
  if (field.picker === 'workQueue' && dataFlow.queueClient) {
    return <WorkQueuePicker node={node} projectId={dataFlow.projectId} queueClient={dataFlow.queueClient} onPropertyChange={onPropertyChange} />;
  }
  if (field.picker === 'fieldsMapping') {
    const requireOne = field.required === true;
    return <FieldsMappingEditor node={node} propertyKey={key} title={field.title} description={field.description} requireOne={requireOne} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} contracts={dataFlow.agentContracts} />;
  }
  if (field.picker === 'reportingFields') {
    return <ReportingFieldsEditor node={node} title={field.title} description={field.description} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} contracts={dataFlow.agentContracts} />;
  }
  // The Calculate step's "Values to calculate" editor, and the Decision's "compare with" chooser (the CompareWithBinding property is drawn inside it).
  if (field.picker === 'calculate') {
    return <CalculateEditor node={node} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} contracts={dataFlow.agentContracts} />;
  }
  if (field.picker === 'compareWith') {
    return <DecisionCompareEditor node={node} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} contracts={dataFlow.agentContracts} />;
  }
  if (field.picker === 'compareWithOption') return null;
  // The Router's lines (one row per outgoing connection) and its fallback line chooser (17.1a).
  if (field.picker === 'routerLines') return <RouterLinesEditor node={node} graph={dataFlow.graph} onPropertyChange={onPropertyChange} />;
  if (field.picker === 'routerFallback') return <RouterFallbackPicker node={node} onPropertyChange={onPropertyChange} />;
  if (field.picker === 'table') {
    return <ReadTableEditor node={node} onPropertyChange={onPropertyChange} previewClient={dataFlow.tablePreviewClient} projectId={dataFlow.projectId} canPreview={dataFlow.canPreviewTable} />;
  }
  // A property declared with a catalog picker is edited by AgentPinPicker (the agent field renders both
  // choosers; the version field is owned by it). Keyed on the schema hint, never on the node type.
  if ((field.picker === 'agent' || field.picker === 'agentVersion') && dataFlow.agentCatalog) {
    return field.picker === 'agent' ? <AgentPinPicker node={node} agentCatalog={dataFlow.agentCatalog} onPropertyChange={onPropertyChange} /> : null;
  }
  // The tool.run pin (tool + version choosers, owned by ToolPinPicker) and its generated Arguments fields, likewise keyed on the schema hint.
  if ((field.picker === 'tool' || field.picker === 'toolVersion') && dataFlow.toolCatalog) {
    return field.picker === 'tool' ? <ToolPinPicker node={node} toolCatalog={dataFlow.toolCatalog} projectId={dataFlow.projectId} onPropertyChange={onPropertyChange} /> : null;
  }
  if (field.picker === 'toolArguments' && dataFlow.toolCatalog) {
    return <ToolArgumentsEditor node={node} toolCatalog={dataFlow.toolCatalog} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} readDefinitionManifest={dataFlow.readDefinitionManifest} />;
  }
  // The typed agent input rows, when the pinned version declares an input schema; otherwise this property is shown as plain JSON text.
  if (field.picker === 'agentInput') {
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    const inputSchemaJson = versionId === '' ? null : dataFlow.agentContracts?.get(versionId)?.inputSchemaJson ?? null;
    if (inputSchemaJson && inputSchemaJson.trim() !== '') {
      return <AgentInputEditor node={node} inputSchemaJson={inputSchemaJson} onPropertyChange={onPropertyChange} graph={dataFlow.graph} registry={dataFlow.registry} assets={dataFlow.assets} contracts={dataFlow.agentContracts} />;
    }
  }
  // A JSON Schema property gets the form-and-JSON schema editor (Map Data's output schema).
  if (field.format === 'jsonSchema') {
    return <SchemaEditor idPrefix={`prop-${node.nodeId}-${key}`} label={field.title} value={node.properties[key] ?? ''} onChange={(text) => onPropertyChange(key, text)} hint={field.description} />;
  }
  const currentValue = node.properties[key] ?? field.default ?? '';
  // A checkbox property (Continue if this step fails): stored as the string "true"/"false", off by default.
  if (field.format === 'checkbox') {
    return (
      <div className="flex flex-col gap-1">
        <label htmlFor={inputId} className="flex items-center gap-2 text-sm text-ink">
          <input id={inputId} type="checkbox" checked={currentValue === 'true'} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(key, e.target.checked ? 'true' : 'false')} />
          {field.title}
        </label>
        {field.description && <p className="text-xs text-ink-muted">{field.description}</p>}
      </div>
    );
  }
  const jsonProblem = field.format === 'json' && currentValue.trim() !== '' ? jsonObjectProblem(currentValue) : null;
  const showPicker = field.bindable === true && dataFlow.graph !== undefined && dataFlow.registry !== undefined;
  const credentialAssets = (dataFlow.assets ?? []).filter((a) => a.assetTypeName === 'Credential' && a.credentialScopeName);

  /** Inserts a binding at the caret (or replaces the value for a decision Field, which must be exactly one binding). */
  const insertBinding = (text: string) => {
    if (node.nodeType === 'decision' && key === 'Field') {
      onPropertyChange(key, text);
      return;
    }
    const element = textRef.current;
    const start = element?.selectionStart ?? currentValue.length;
    const end = element?.selectionEnd ?? currentValue.length;
    onPropertyChange(key, currentValue.slice(0, start) + text + currentValue.slice(end));
  };

  const className = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink disabled:opacity-50';
  const disabled = dataFlow.isDisabled?.(node, key) ?? false;

  // A true/false enum drawn as one checkbox, with its caution in a warning box.
  if (field.type === 'enum' && field.control === 'checkbox') {
    return (
      <div className="flex flex-col gap-1">
        <label htmlFor={inputId} className="flex items-center gap-2 text-sm text-ink">
          <input id={inputId} type="checkbox" checked={currentValue === 'true'} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(key, e.target.checked ? 'true' : 'false')} />
          {field.title}
        </label>
        {field.warning && <p className="text-xs px-2 py-1 rounded-sm bg-warning-tint text-warning" data-testid={`prop-${node.nodeId}-${key}-warning`}>{field.warning}</p>}
        {field.description && <p className="text-xs text-ink-muted">{field.description}</p>}
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={inputId} className="text-xs text-ink-soft">
        {field.title}
        {field.required && <span className="text-danger"> *</span>}
      </label>
      {field.type === 'enum' ? (
        <select id={inputId} value={currentValue} disabled={disabled} className={className} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(key, e.target.value)}>
          <option value="">— choose —</option>
          {(field.enumValues ?? []).map((value) => (
            <option key={value} value={value}>
              {field.enumLabels?.[value] ?? value}
            </option>
          ))}
        </select>
      ) : field.multiline ? (
        <textarea
          id={inputId}
          value={currentValue}
          className={field.format === 'json' ? `${className} font-mono` : className}
          ref={(el) => {
            textRef.current = el;
          }}
          rows={field.format === 'json' ? 8 : 4}
          spellCheck={false}
          onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(key, e.target.value)}
        />
      ) : (
        <input
          id={inputId}
          value={currentValue}
          className={className}
          ref={(el) => {
            textRef.current = el;
          }}
          type={field.type === 'number' ? 'number' : 'text'}
          min={field.min}
          max={field.max}
          disabled={disabled}
          placeholder={field.placeholder}
          onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(key, e.target.value)}
        />
      )}
      {showPicker && (
        <BindingPicker
          graph={dataFlow.graph!}
          registry={dataFlow.registry!}
          nodeId={node.nodeId}
          assets={dataFlow.assets}
          contracts={dataFlow.agentContracts}
          describedBy={inputId}
          quickPicks={field.quickPicks}
          onInsert={insertBinding}
        />
      )}
      {field.credentialScope && (
        <div className="flex flex-col gap-1">
          <select
            aria-label="Credential asset"
            value=""
            onChange={(e: ChangeEvent<HTMLSelectElement>) => {
              const chosen = credentialAssets.find((a) => a.name === e.target.value);
              if (chosen?.credentialScopeName) onPropertyChange(key, chosen.credentialScopeName);
            }}
            className="border border-border rounded-sm px-2 py-1 text-xs bg-surface text-ink"
          >
            <option value="">Use a Credential asset…</option>
            {credentialAssets.map((a) => (
              <option key={`${a.projectId ?? 'tenant'}-${a.name}`} value={a.name}>
                {a.name} → scope {a.credentialScopeName}
              </option>
            ))}
          </select>
          <p className="text-[10px] text-ink-muted">Only the asset&apos;s scope name is stored. The secret is checked out by the Credential Broker at run time and is never shown or substituted into a value.</p>
        </div>
      )}
      {field.required && field.requiredMessage && currentValue.trim() === '' && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid={`prop-${node.nodeId}-${key}-required`}>
          {field.requiredMessage}
        </p>
      )}
      {jsonProblem && (
        <p className="text-xs px-2 py-1 rounded-sm bg-danger-tint text-danger" role="alert" data-testid={`prop-${node.nodeId}-${key}-json-problem`}>
          {jsonProblem}
        </p>
      )}
      {field.description && <p className="text-xs text-ink-muted">{field.description}</p>}
    </div>
  );
}

/**
 * Checks that a JSON-valued property holds a JSON object.
 * @param text The property value.
 * @returns A sentence for text that is not a JSON object, or null when it is one. Binding text inside the strings is fine; only the JSON shape is checked.
 */
function jsonObjectProblem(text: string): string | null {
  const parsed = parseMapping(text);
  return parsed.ok ? null : parsed.error;
}

/**
 * Checks the selected node's bindings: graph rules (reachability, unknown node/field, loop-only
 * names - shared with GraphValidator) plus asset rules that need the asset list (exists, not a
 * Credential). Asset checks are skipped while the asset list is unknown.
 */
function bindingIssuesFor(node: GraphNode, dataFlow: DataFlowContext, definition: INodeTypeDefinition | undefined): ValidationIssue[] {
  if (!dataFlow.graph || !dataFlow.registry) return [];
  const issues = validateNodeBindings(dataFlow.graph, dataFlow.registry, node);

  if (dataFlow.assets) {
    const schema = definition?.getPropertySchema() ?? {};
    for (const [key, value] of Object.entries(node.properties)) {
      if (!schema[key]?.bindable) continue;
      for (const reference of findBindingReferences(value)) {
        if (reference.root !== 'asset') continue;
        const matches = dataFlow.assets.filter((a) => a.name === reference.id);
        if (matches.length === 0) {
          issues.push({ severity: 'blocking', code: 'BINDING_UNKNOWN_ASSET', message: `Asset "${reference.id}" in {{${reference.text}}} was not found in this project or the tenant.`, nodeId: node.nodeId });
        } else if (matches.every((a) => a.assetTypeName === 'Credential')) {
          issues.push({ severity: 'blocking', code: 'BINDING_CREDENTIAL_ASSET', message: `"${reference.id}" is a Credential asset. Credentials are never inserted into values; select it in a Credential scope field instead.`, nodeId: node.nodeId });
        }
      }
    }
  }

  return issues;
}

/**
 * Renders one labeled input per schema field, grouped into "Input"/"Config" subsections by each
 * field's declared `role` (see INodeTypeDefinition.ts's own doc comment on why every property
 * must declare one), plus a read-only "Output" section listing what the node type produces (when
 * it declares `getOutputSchema()`), plus the display-name field and the node-level actions (set
 * as start / delete).
 *
 * Steps:
 * 1. Render the display name as a plain text field - it is not part of any node type's own schema
 *    (every node type shares it), so it is handled once here rather than duplicated per schema.
 * 2. Split getPropertySchema()'s entries by `role` into "input" and "config" groups, and render
 *    each under its own subheading - this is purely a display grouping, not a change to how a
 *    field is validated or saved, so both groups still call the same onPropertyChange.
 * 3. If the node type defines `getOutputSchema()`, render its fields read-only (name + type only,
 *    no input control) below the editable sections - these aren't user-settable, they describe
 *    what the node hands back once a real execution engine exists (see getOutputSchema's own doc
 *    comment on INodeTypeDefinition for why nothing wires this today).
 * 4. Every input carries a real, associated `<label>` (via htmlFor/id) - no icon-only or
 *    unlabeled control, per this chunk's accessibility bar.
 */
export function NodePropertyEditor({ node, definition, isStart, onPropertyChange, onDisplayNameChange, onSetAsStart, onDelete, graph, registry, assets, agentCatalog, toolCatalog, projectId, agentContracts, capabilityUse, readDefinitionManifest, tablePreviewClient, canPreviewTable, queueClient, hasQueueTrigger }: NodePropertyEditorProps) {
  const dataFlow: DataFlowContext = { graph, registry, assets, agentCatalog, toolCatalog, projectId, agentContracts, readDefinitionManifest, tablePreviewClient, canPreviewTable, queueClient, isDisabled: definition?.isPropertyDisabled?.bind(definition) };
  const bindingIssues = bindingIssuesFor(node, dataFlow, definition);
  const schema = definition?.getPropertySchema() ?? {};
  const outputSchema = definition?.getOutputSchema?.(node);
  const entries = Object.entries(schema).filter(([key, field]) => field.picker !== 'connector' && field.picker !== 'connectorOperation' && (definition?.isPropertyApplicable?.(node, key, { agentContracts, hasQueueTrigger }) ?? true));
  const hasConnectorPicker = Object.values(schema).some((field) => field.picker === 'connector');
  // Send email: one grouped form (schema hint `picker: 'email'`) replaces the Input and Config sections.
  const hasEmailForm = Object.values(schema).some((field) => field.picker === 'email');
  const inputFields = hasEmailForm ? [] : entries.filter(([, field]) => field.role === 'input');
  const configFields = hasEmailForm ? [] : entries.filter(([, field]) => field.role === 'config');
  const outputEntries = outputSchema ? Object.entries(outputSchema) : [];

  return (
    <div className="flex flex-col gap-3 p-3" data-testid="node-property-editor">
      <h2 className="text-sm font-semibold text-ink">{definition?.displayName ?? node.nodeType} — {node.nodeId}</h2>

      <div className="flex flex-col gap-1">
        <label htmlFor="displayName" className="text-xs text-ink-soft">Display name</label>
        <input
          id="displayName"
          type="text"
          value={node.displayName ?? ''}
          onChange={(e: ChangeEvent<HTMLInputElement>) => onDisplayNameChange(e.target.value)}
          className="border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink"
        />
      </div>

      {hasConnectorPicker && <ConnectorOperationPicker node={node} onPropertyChange={onPropertyChange} />}

      {hasEmailForm && <EmailSendEditor node={node} onPropertyChange={onPropertyChange} graph={graph} registry={registry} assets={assets} agentContracts={agentContracts} projectId={projectId} />}

      {inputFields.length > 0 && (
        <div className="flex flex-col gap-3" data-testid="node-property-input-section">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Input</h3>
          {inputFields.map((entry) => (
            <EditableField key={entry[0]} entry={entry} node={node} onPropertyChange={onPropertyChange} dataFlow={dataFlow} />
          ))}
        </div>
      )}

      {configFields.length > 0 && (
        <div className="flex flex-col gap-3" data-testid="node-property-config-section">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Config</h3>
          {configFields.map((entry) => (
            <EditableField key={entry[0]} entry={entry} node={node} onPropertyChange={onPropertyChange} dataFlow={dataFlow} />
          ))}
        </div>
      )}

      <CanUseList node={node} model={capabilityUse} projectId={projectId ?? null} />

      {bindingIssues.length > 0 && (
        <div className="flex flex-col gap-1" role="alert" data-testid="node-binding-issues">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Binding problems</h3>
          {bindingIssues.map((issue, i) => (
            <p key={`${issue.code}-${i}`} className={`text-xs px-2 py-1 rounded-sm ${issue.severity === 'blocking' ? 'bg-danger-tint text-danger' : 'bg-warning-tint text-warning'}`}>
              {issue.message}
            </p>
          ))}
        </div>
      )}

      {outputEntries.length > 0 && (
        <div className="flex flex-col gap-2 pt-2 border-t border-line" data-testid="node-property-output-section">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Output</h3>
          <p className="text-xs text-ink-muted">What this node produces when it runs (read-only). Later steps can use these through Insert binding.</p>
          {definition?.outputNote && <p className="text-xs px-2 py-1 rounded-sm bg-surface-2 text-ink-soft" data-testid="node-output-note">{definition.outputNote}</p>}
          {outputEntries.map(([key, field]) => (
            <div key={key} className="flex items-baseline justify-between gap-2 text-sm">
              <span className="text-ink">{field.title}</span>
              <span className="text-xs text-ink-soft">{field.type}</span>
            </div>
          ))}
        </div>
      )}

      <div className="flex gap-2 pt-2 border-t border-line">
        <button
          type="button"
          onClick={onSetAsStart}
          disabled={isStart}
          className="text-sm px-2 py-1 rounded-sm border border-border bg-surface text-ink disabled:opacity-50"
        >
          {isStart ? 'Start node' : 'Set as start'}
        </button>
        <Button variant="danger-text" onClick={onDelete} className="border border-danger">
          Delete node
        </Button>
      </div>
    </div>
  );
}
