// File: INodeTypeDefinition.ts
// The TypeScript realization of component-technical-specification.md §2's INodeTypeDefinition
// contract, verbatim in shape (typeId/category/getPropertySchema/validate) -- kept in its own file
// because it is the OCP seam the spec calls out explicitly ("new node types... are added by
// registering an INodeTypeDefinition... without modifying the canvas engine"): the canvas,
// property editor, and validator all depend on this interface alone, never on a concrete node
// type's class.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { CapabilityUseModel } from '../validation/capabilityLinks';

/**
 * A minimal JSON-Schema-shaped description of a node's property form -- enough structure for
 * PropertyEditor to render real inputs (string/number/enum) and for a node type's own validate()
 * to check required/enum constraints, without pulling in a full JSON Schema validator library for
 * what is, in this graph model, always a flat string-keyed property bag.
 */
export interface JsonSchemaProperty {
  readonly type: 'string' | 'number' | 'enum' | 'object' | 'array' | 'boolean';
  readonly title: string;
  readonly required?: boolean;
  readonly default?: string;
  /** Only present when type is "enum" -- the allowed values, e.g. populated from the real connector catalog for toolkit.http's ConnectorType field. */
  readonly enumValues?: readonly string[];
  /** Optional readable labels for the allowed values (the value is saved, the label is shown), for example single shown as "One item (use inside For Each)". */
  readonly enumLabels?: Readonly<Record<string, string>>;
  /** Short help text shown under the field in PropertyEditor. */
  readonly description?: string;
  /**
   * Declares what this property IS, for getPropertySchema() fields:
   * - 'input' -- per-run data the node acts on (e.g. toolkit.http's Url/Body), the kind of value a
   *   real execution engine would eventually wire from an upstream node's declared output.
   * - 'config' -- authored once, fixed for every run of this node (e.g. an HTTP Method, an SLA
   *   window) -- never sourced from another node.
   * A field returned from getOutputSchema() instead uses 'output' -- the role is moot there (an
   * output field is never user-editable), but every JsonSchemaProperty must declare SOME role so a
   * reviewer can see each property's classification was a deliberate choice, never an omission.
   * This is authoring-time documentation only: no execution engine reads this field today (the
   * Tier 2.5 Agent Runner/Executor is out of scope here) -- it exists purely so Studio's property
   * editor and the AI Assist chat can discover and explain/configure a node type's shape.
   */
  readonly role: 'input' | 'config' | 'output';
  /**
   * True when the runner resolves `{{ ... }}` bindings (see dataMapping/bindingSyntax.ts) inside this
   * property's value. ONLY input-role properties can be bindable, and each one MUST have a matching
   * entry in the Agent Runner's NodeBindings.BindableKeys table (Application/Bindings/NodeBindings.cs):
   * a binding in a property the runner does not resolve would silently stay literal text, which is
   * exactly the "Studio-only fake" this flag exists to rule out. Config properties (prompts, methods,
   * credential scopes) are deliberately never bindable.
   */
  readonly bindable?: boolean;
  /** Render a multi-line text area (for values that hold several lines, such as transform.set's Fields). */
  readonly multiline?: boolean;
  /**
   * Marks a text property whose value is JSON: 'json' (a JSON object, for example Map Data's Mapping) or 'jsonSchema'
   * (a JSON Schema object, for example Map Data's OutputSchemaJson). The editor then checks the syntax as you type
   * and, for a schema, offers the property-list form. The server re-validates both when the workflow is saved.
   */
  readonly format?: 'json' | 'jsonSchema' | 'checkbox';
  /** True when this property names a Credential Broker scope: the editor offers Credential assets here (and only here) and fills in the asset's scope name. The secret is never shown or substituted. */
  readonly credentialScope?: boolean;
  /**
   * Marks a property the editor fills from a catalog picker instead of a text box: 'agent' is the
   * agent chooser (it also renders the version chooser), 'agentVersion' is the version property that
   * chooser owns. The editor switches on this generic hint, never on a node type.
   */
  /** Text shown in the empty input (Read table's File field). */
  readonly placeholder?: string;
  /** The sentence shown under a required field that is empty (instead of nothing), for example "Choose the file to read.". */
  readonly requiredMessage?: string;
  /** 'file' adds the file quick picks (first email attachment, the current loop item's file) to this property's binding picker. */
  readonly quickPicks?: 'file';
  /** Smallest and largest whole value a number property accepts; the editor sets them on the input and the node type's validate() enforces them. */
  readonly min?: number;
  readonly max?: number;
  /** 'checkbox' draws a true/false enum as one checkbox (values "true" and "false"). */
  readonly control?: 'checkbox';
  /** A caution shown in a warning box under the field (for example that a value is untrusted data). */
  readonly warning?: string;
  readonly picker?: 'agent' | 'agentVersion' | 'connector' | 'connectorOperation' | 'tool' | 'toolVersion' | 'toolArguments' | 'agentInput' | 'table' | 'tableOption' | 'email' | 'emailOption' | 'workQueue' | 'fieldsMapping' | 'reportingFields' | 'calculate' | 'compareWith' | 'compareWithOption' | 'routerLines' | 'routerFallback';
}

/** A node type's full property schema: one entry per property key. */
export type JsonSchema = Readonly<Record<string, JsonSchemaProperty>>;

/** The four node categories the canvas renders with a distinct shape/color -- see NodeShape.tsx. */
export type NodeCategory = 'action' | 'decision' | 'human' | 'control';

/** What the Agent Catalog says about one pinned agent version. */
export type AgentPinStatus = 'published' | 'draft' | 'not-found';

/**
 * Cross-cutting facts about the workflow being validated that a single node type may need but the
 * graph document itself does not carry (additive, optional - a caller that has none simply gets
 * the checks that do not need it).
 */
export interface NodeValidationContext {
  /** The id of the workflow definition being edited -- lets workflow.call reject a self-call at authoring time. */
  readonly currentWorkflowId?: string;
  /** True when the workflow has a Queue trigger (so it is a work queue performer and its End step offers a Result). Absent means not known. */
  readonly hasQueueTrigger?: boolean;
  /**
   * What the Agent Catalog says about each pinned agent version, keyed by lower-case agentVersionId.
   * Absent (or a version missing from the map) means "not known yet", so the pin check is skipped
   * rather than guessed; the server's promotion gate is the authority either way.
   */
  readonly agentVersionPins?: ReadonlyMap<string, AgentPinStatus>;
  /**
   * The input and output schemas of each pinned agent version, keyed by lower-case agentVersionId (build-agent-contracts).
   * Absent, or a version missing from the map, means "not known yet": the type checks that need a schema are skipped.
   */
  readonly agentContracts?: ReadonlyMap<string, AgentContract>;
  /**
   * What each pinned agent version can use (its capabilities) and whether this project has an approved link to each connection, keyed by lower-case
   * agentVersionId (build-capabilities-17d). Absent means not known yet: no link warning is given. The same items feed the inspector's Can use list.
   */
  readonly capabilityUse?: CapabilityUseModel;
}

/** The contract of one agent version as the catalog serves it: the schemas as JSON text, null when the version declares none. */
export interface AgentContract {
  readonly inputSchemaJson: string | null;
  readonly outputSchemaJson: string | null;
}

/**
 * Describes one node type available on the canvas palette -- implemented once per node type and
 * registered at startup via {@link buildNodeTypeRegistry}. Mirrors
 * component-technical-specification.md §2's INodeTypeDefinition exactly.
 */
export interface INodeTypeDefinition {
  /** e.g. "toolkit.http" -- matches the real NodeType string the Agent Runner's own INodeExecutor.CanHandle checks (see ToolkitActionNodeExecutor.NodeType), never a Studio-invented name. */
  readonly typeId: string;
  readonly category: NodeCategory;
  /** Shown in the palette and as the node's default label. */
  readonly displayName: string;
  /**
   * Which palette section this type is listed under (e.g. "Actions", "Flow control"). Optional --
   * when absent the palette falls back to a title derived from {@link category}. Needed because
   * the category (which mirrors the server descriptors) is coarser than the palette sections,
   * so category alone cannot group them usefully.
   */
  readonly paletteGroup?: string;
  /**
   * Optional glyph hint for a future canvas that wants to distinguish same-category types
   * visually (e.g. "fork", "join", "timer", "loop", "subworkflow", "notify"). Nothing renders it
   * yet -- NodeShape draws by category alone; this is the additive extension point for that follow-up.
   */
  readonly glyph?: string;
  /** Short sub-label the canvas renders under the node's title (e.g. "HITL wait — pauses the run" for approval.human), per this chunk's own AX requirement to match atlas §02's visual language. */
  readonly subLabel?: string;
  /** Optional: the canvas sub-label for one node as configured (Read table shows its sheet and header row). When present it wins over {@link subLabel}. */
  readonly subLabelFor?: (node: GraphNode) => string;

  /** JSON Schema used to render and validate the node's property editor. */
  getPropertySchema(): JsonSchema;

  /**
   * Describes what this node type produces when it runs, for authoring-time documentation only -
   * no execution engine currently consumes this (see this method's own call sites: PropertyEditor's
   * read-only "Output" section and the AI chat's node-type description). Omit entirely (undefined)
   * for a node type that produces nothing a downstream node could reference (e.g. a pure router).
   *
   * Since data flow shipped, these keys ARE consumed: they populate the binding picker and the
   * validator's unknown-field check, and they must be the exact JSON property names the Agent Runner
   * emits at runtime (the runner matches names exactly first, then case-insensitively when unambiguous).
   * The optional `node` argument lets a type whose output depends on its configuration (transform.set)
   * describe THIS node's fields.
   */
  getOutputSchema?(node?: GraphNode): JsonSchema;

  /** An optional plain sentence shown under the Output list (how to use the output, for example looping over items). */
  readonly outputNote?: string;

  /**
   * Whether one schema property applies to this node as configured (added 2026-11-15). The property
   * editor hides a property that does not apply (toolkit.http's Url, Method and Body belong to the
   * HttpApi request operation only); its stored value is never removed. Omit when every property always applies.
   */
  isPropertyApplicable?(node: GraphNode, key: string, context?: Pick<NodeValidationContext, 'agentContracts' | 'hasQueueTrigger'>): boolean;

  /** Whether one schema property is shown but cannot be edited right now (Read work queue items: From while the last-N-hours value is set). Its value is kept. Omit when no property is ever disabled. */
  isPropertyDisabled?(node: GraphNode, key: string): boolean;

  /**
   * Validates one node instance beyond generic schema validation.
   *
   * Steps:
   * 1. Validate the node's properties against getPropertySchema() (required fields present,
   *    enum values within the allowed set).
   * 2. Run any type-specific structural rule (e.g. a terminal node must have zero outgoing
   *    edges).
   * 3. Return a list of ValidationIssue, empty if the node is valid -- never throw.
   */
  validate(node: GraphNode, graph: WorkflowGraph, context?: NodeValidationContext): ValidationIssue[];
}
