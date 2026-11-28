// File: queueStepNodeTypes.ts
// The "queue.add_item" ("Add to work queue") and "queue.read_items" ("Read work queue items") node types of queue dispatch (build-queue-dispatch, queue step 13).
// These are the work queues of a workflow's data, never the machine or runner queues. Property names, types, defaults and allowed values match the server
// descriptors exactly (the parity test enforces it). The work queue is chosen by name from the workflow's own project, but only its id is saved (QueueId is pinned
// configuration, never bindable). Add to work queue has a single mode and a bulk mode; the bulk-only properties (Rows, OnDuplicate, MaxRows) apply only to bulk.
// Read work queue items offers its filters too (Status, Batch, last N hours or From/To, Max items, If more items match, Include item content), as the approved mockup shows.
// Type ids match the Agent Runner executors' NodeType constants.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { MAX_BULK_ROWS, fieldsMappingProblems, readReportingFields, reportingFieldProblems } from './queueFields';
import { RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** Must match the Agent Runner's queue.add_item executor node type. */
export const QUEUE_ADD_TYPE_ID = 'queue.add_item';

/** Must match the Agent Runner's queue.read_items executor node type. */
export const QUEUE_READ_TYPE_ID = 'queue.read_items';

/** The property that pins the work queue's id. */
export const QUEUE_ID_KEY = 'QueueId';

/** The shape of a GUID (the only value QueueId may hold). */
const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The help line under the work queue picker (shared by both steps). */
export const WORK_QUEUE_HELP =
  "Lists only the work queues of this workflow's project. You choose by name; the step saves the queue's id. The queue is fixed, so a value in a row can never send work to another queue.";

/** The properties that apply to bulk mode only. */
const BULK_ONLY_KEYS = new Set(['Rows', 'OnDuplicate', 'MaxRows']);

const addSchema: JsonSchema = {
  QueueId: { type: 'string', title: 'Work queue', required: true, role: 'config', picker: 'workQueue', description: WORK_QUEUE_HELP },
  Mode: {
    type: 'enum',
    title: 'Add',
    role: 'config',
    default: 'single',
    enumValues: ['single', 'bulk'],
    enumLabels: { single: 'One item (use inside For Each)', bulk: 'One item per row of a list (bulk)' },
    description: 'Bulk adds every row in one step, without a For Each. Use For Each only when each row needs its own steps first.',
  },
  Rows: {
    type: 'string',
    title: 'Rows',
    role: 'input',
    bindable: true,
    placeholder: '{{nodes.read_attachment.output.rows}}',
    description: 'A list from an earlier step, for example Read table. In the fields below, {{item.X}} is the current row.',
  },
  Content: {
    type: 'string',
    title: 'Fields',
    required: true,
    role: 'input',
    bindable: true,
    picker: 'fieldsMapping',
    description: "These become the item's content. The performer workflow receives them as its input.",
  },
  Reference: {
    type: 'string',
    title: 'Reference (optional)',
    role: 'input',
    bindable: true,
    description: 'Shown in the queue. Must be unique in the queue.',
  },
  BatchId: {
    type: 'string',
    title: 'Batch (optional)',
    role: 'input',
    bindable: true,
    description: "Groups this dispatch's items so a summary can find them.",
  },
  OnDuplicate: {
    type: 'enum',
    title: 'If a reference is already in the queue',
    role: 'config',
    default: 'skip',
    enumValues: ['skip', 'fail'],
    enumLabels: { skip: 'Skip that row', fail: 'Fail the step, add nothing' },
    description: 'All rows are checked first; a bad row fails the step and adds nothing. Rows are added together, so it is all or nothing. Output: added, skipped, itemIds.',
  },
  MaxRows: {
    type: 'number',
    title: 'Max rows',
    role: 'config',
    default: '500',
    description: 'The most rows the list may have, 1 to 500. A longer list fails the step and nothing is added.',
  },
  ReportingFields: {
    type: 'string',
    title: 'Reporting fields (optional)',
    role: 'input',
    bindable: true,
    picker: 'reportingFields',
    description: 'Typed fields shown next to each item in Runs > Work queues and in the CSV export.',
  },
  ...RETRY_POLICY_SCHEMA,
};

/** The most items one read may return (and the largest Max items). */
export const MAX_READ_ITEMS = 500;

/** The longest look-back, in hours (thirty days). */
export const MAX_SINCE_HOURS = 720;

/** The shared hint about the two ways to limit by time. */
const EITHER_HINT = 'Use either From or the last N hours, not both.';

const readSchema: JsonSchema = {
  QueueId: { type: 'string', title: 'Work queue', required: true, role: 'config', picker: 'workQueue', description: WORK_QUEUE_HELP },
  Status: {
    type: 'enum',
    title: 'Status',
    role: 'config',
    default: 'any',
    enumValues: ['any', 'New', 'InProgress', 'Successful', 'Failed', 'Abandoned'],
    enumLabels: { any: 'Any', New: 'New', InProgress: 'In progress', Successful: 'Successful', Failed: 'Failed', Abandoned: 'Abandoned' },
    description: 'Keep only items in this status.',
  },
  BatchId: { type: 'string', title: 'Batch (optional)', role: 'input', bindable: true, description: 'Keep only the items added with this batch id.' },
  SinceHours: {
    type: 'number',
    title: 'In the last N hours',
    role: 'config',
    min: 1,
    max: MAX_SINCE_HOURS,
    description: `Keep items created in the last N hours (1 to ${MAX_SINCE_HOURS}). ${EITHER_HINT}`,
  },
  CreatedFrom: {
    type: 'string',
    title: 'Or from (UTC)',
    role: 'input',
    bindable: true,
    placeholder: '2026-11-28T00:00:00Z',
    description: `Keep items created at or after this time (ISO 8601, with a Z). ${EITHER_HINT}`,
  },
  CreatedTo: { type: 'string', title: 'Until (UTC, optional)', role: 'input', bindable: true, placeholder: '2026-11-29T00:00:00Z', description: 'Keep items created before this time (ISO 8601, with a Z).' },
  MaxItems: { type: 'number', title: 'Max items', role: 'config', default: '100', min: 1, max: MAX_READ_ITEMS, description: `The most items to return, 1 to ${MAX_READ_ITEMS}.` },
  IfMoreItems: {
    type: 'enum',
    title: 'If more items match',
    role: 'config',
    default: 'fail',
    enumValues: ['fail', 'takeFirst'],
    enumLabels: { fail: 'Stop with an error', takeFirst: 'Take the first ones' },
    description: 'Take the first ones keeps the oldest Max items and sets truncated to true.',
  },
  IncludeContent: {
    type: 'enum',
    title: 'Include item content',
    role: 'config',
    default: 'false',
    enumValues: ['true', 'false'],
    control: 'checkbox',
    warning: 'Content may include email text. Treat it as untrusted.',
  },
  ...RETRY_POLICY_SCHEMA,
};

/**
 * Checks the one property both queue steps share: the pinned work queue id.
 * @param node The node.
 * @param issues The list to add to.
 * @remarks Steps: a blank id is already reported by the schema check (the picker also says "Choose a queue."); a present id must be a literal GUID, so a binding or a name is QUEUE_ID_INVALID.
 */
function checkQueueId(node: GraphNode, issues: ValidationIssue[]): void {
  const id = (node.properties[QUEUE_ID_KEY] ?? '').trim();
  if (id !== '' && !GUID_PATTERN.test(id)) {
    issues.push({ severity: 'blocking', code: 'QUEUE_ID_INVALID', message: `Work queue step "${node.nodeId}": choose a work queue from the list; the step saves its id, not a name or a binding.`, nodeId: node.nodeId });
  }
}

/**
 * Whether a property of Add to work queue applies to the step as configured.
 * @param node The node.
 * @param key The property key.
 * @returns False for a bulk-only property while the mode is single; true otherwise.
 */
function isAddPropertyApplicable(node: GraphNode, key: string): boolean {
  return !BULK_ONLY_KEYS.has(key) || (node.properties.Mode ?? 'single') === 'bulk';
}

/**
 * Validates an Add to work queue node.
 * @param node The node.
 * @param _graph The graph (unused).
 * @returns The blocking issues, empty when the step is valid.
 * @remarks
 * Steps:
 * 1. Generic schema check (a work queue and Fields are required; Mode and On duplicate come from their lists).
 * 2. QueueId, when present, is a GUID.
 * 3. Fields: names of letters, digits and underscores, each once.
 * 4. Bulk only: Rows is required, Max rows is a whole number from 1 to 500.
 * 5. Reporting fields: at most 30, valid names, a value each.
 * 6. The optional retry policy.
 */
function validateAdd(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
  const issues = validateAgainstSchema(node, addSchema, QUEUE_ADD_TYPE_ID);
  const blocking = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });
  checkQueueId(node, issues);

  for (const problem of fieldsMappingProblems(node.properties.Content ?? '', false)) {
    blocking('QUEUE_CONTENT_FIELDS_INVALID', `Add to work queue "${node.nodeId}": ${problem}`);
  }

  if ((node.properties.Mode ?? 'single') === 'bulk') {
    if ((node.properties.Rows ?? '').trim() === '') blocking('QUEUE_BULK_ROWS_MISSING', `Add to work queue "${node.nodeId}": choose the list of rows to add.`);
    const max = (node.properties.MaxRows ?? '').trim();
    if (max !== '' && (!/^\d+$/.test(max) || Number(max) < 1 || Number(max) > MAX_BULK_ROWS)) {
      blocking('QUEUE_MAX_ROWS_INVALID', `Add to work queue "${node.nodeId}": Max rows must be a whole number from 1 to ${MAX_BULK_ROWS}.`);
    }
  }

  const reporting = readReportingFields(node.properties.ReportingFields ?? '');
  if (!reporting.ok) blocking('QUEUE_REPORTING_FIELDS_INVALID', `Add to work queue "${node.nodeId}": ${reporting.error}`);
  else for (const problem of reportingFieldProblems(reporting.rows)) blocking('QUEUE_REPORTING_FIELDS_INVALID', `Add to work queue "${node.nodeId}": ${problem}`);

  return [...issues, ...validateRetryPolicy(node, QUEUE_ADD_TYPE_ID)];
}

/** The "Add to work queue" node type definition. */
export const queueAddNodeType: INodeTypeDefinition = {
  typeId: QUEUE_ADD_TYPE_ID,
  category: 'action',
  displayName: 'Add to work queue',
  paletteGroup: 'Actions',
  /** Exposes the work queue, mode, fields, reporting fields and retry keys to the property editor. */
  getPropertySchema: () => addSchema,
  isPropertyApplicable: isAddPropertyApplicable,
  /** The output names the Agent Runner emits (single: itemId; bulk: added, skipped, itemIds). */
  getOutputSchema: (): JsonSchema => ({
    itemId: { type: 'string', title: 'Item id (one item)', role: 'output' },
    added: { type: 'number', title: 'Added (bulk)', role: 'output' },
    skipped: { type: 'number', title: 'Skipped (bulk: reference already in the work queue)', role: 'output' },
    itemIds: { type: 'array', title: 'Item ids (bulk)', role: 'output' },
    duplicate: { type: 'boolean', title: 'Duplicate (an exact replay; nothing was added again)', role: 'output' },
    queueId: { type: 'string', title: 'Work queue id', role: 'output' },
    batchId: { type: 'string', title: 'Batch id', role: 'output' },
    reference: { type: 'string', title: 'Reference', role: 'output' },
  }),
  validate: validateAdd,
};

/**
 * Whether a property of Read work queue items is shown but locked right now.
 * @param node The node.
 * @param key The property key.
 * @returns True for From while the last-N-hours value is set, and for the last-N-hours value while From is set; false otherwise. Values are kept, never cleared.
 */
function isReadPropertyDisabled(node: GraphNode, key: string): boolean {
  if (key === 'CreatedFrom') return (node.properties.SinceHours ?? '').trim() !== '';
  if (key === 'SinceHours') return (node.properties.CreatedFrom ?? '').trim() !== '';
  return false;
}

/**
 * Checks a whole-number property that has a range.
 * @param value The saved text (blank means not set).
 * @param min The smallest allowed value.
 * @param max The largest allowed value.
 * @returns True when the value is blank or a whole number in range.
 */
function wholeNumberInRange(value: string | undefined, min: number, max: number): boolean {
  const text = (value ?? '').trim();
  return text === '' || (/^\d+$/.test(text) && Number(text) >= min && Number(text) <= max);
}

/**
 * Validates a Read work queue items node.
 * @param node The node.
 * @param _graph The graph (unused).
 * @returns The blocking issues: the schema check, the work queue id shape, the filter rules and the retry policy.
 * @remarks Steps: schema check; the work queue id is a literal GUID; Max items and the last-N-hours value are whole numbers in range; From and the last-N-hours value are not both set; then the retry policy.
 */
function validateRead(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
  const issues = validateAgainstSchema(node, readSchema, QUEUE_READ_TYPE_ID);
  const blocking = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });
  checkQueueId(node, issues);
  if (!wholeNumberInRange(node.properties.MaxItems, 1, MAX_READ_ITEMS)) blocking('QUEUE_MAX_ITEMS_INVALID', `Read work queue items "${node.nodeId}": Max items must be a whole number from 1 to ${MAX_READ_ITEMS}.`);
  if (!wholeNumberInRange(node.properties.SinceHours, 1, MAX_SINCE_HOURS)) blocking('QUEUE_SINCE_HOURS_INVALID', `Read work queue items "${node.nodeId}": the last N hours must be a whole number from 1 to ${MAX_SINCE_HOURS}.`);
  if ((node.properties.SinceHours ?? '').trim() !== '' && (node.properties.CreatedFrom ?? '').trim() !== '') blocking('QUEUE_READ_TIME_FILTER_CONFLICT', `Read work queue items "${node.nodeId}": ${EITHER_HINT}`);
  return [...issues, ...validateRetryPolicy(node, QUEUE_READ_TYPE_ID)];
}

/** The "Read work queue items" node type definition. */
export const queueReadNodeType: INodeTypeDefinition = {
  typeId: QUEUE_READ_TYPE_ID,
  category: 'action',
  displayName: 'Read work queue items',
  paletteGroup: 'Actions',
  /** Exposes the work queue, the filters and the retry keys to the property editor. */
  getPropertySchema: () => readSchema,
  isPropertyDisabled: isReadPropertyDisabled,
  outputNote: 'Output: items, count, truncated. Loop over items with For Each (Path: items).',
  /** The output names the Agent Runner emits. */
  getOutputSchema: (): JsonSchema => ({
    items: {
      type: 'array',
      title: 'Items (itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error, result, resultError, fields, outcome, category, reasonCode, errorMessage, source, addedByRunId, inputFields, content)',
      role: 'output',
    },
    count: { type: 'number', title: 'Count', role: 'output' },
    truncated: { type: 'boolean', title: 'Truncated (more items matched than Max items)', role: 'output' },
    untrusted: { type: 'boolean', title: 'Untrusted (always true: values are data)', role: 'output' },
  }),
  validate: validateRead,
};
