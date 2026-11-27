/**
 * File: dataWords.ts
 * Added 2026-11-27 (build-project-connections-b, B4). Plain words for the Data tab and the query editor: the kind and status labels,
 * the input types in words (whole number, number, text, true or false, date, date and time, ID), the four lines of the Checks card
 * mapped from the check result, and one sentence per refusal code of the data routes and the query test. The server sends stable codes
 * and fixed text; nothing a database returned is worded here. No function in this file touches a network, storage or a log.
 */
import { ApiError } from '@/shared/api/errors';
import type { QueryCheckResult, QueryParameterInput, QueryParameterType } from '@/shared/api/IConnectionDataClient';

/** Plain label of an item kind. */
const KIND_LABELS: Record<string, string> = {
  table: 'Table',
  view: 'View',
  indexedView: 'Indexed view',
  materializedView: 'Materialized view',
  query: 'Query',
  tableOrView: 'Table or view',
};

/**
 * Words an item kind.
 * @param kind The server's kind value.
 * @returns The label; an unknown kind is shown as it is.
 */
export function dataKindLabel(kind: string): string {
  return KIND_LABELS[kind] ?? kind;
}

/** The tooltip the SE-B18 rule asks for on a "Removed when approved" row. */
export const REMOVED_TOOLTIP = 'Tools pinned to an earlier version keep running it; archive the tool or change the links to stop it.';

/** Plain label, and whether it is a warning, per status. */
const STATUS_WORDS: Record<string, { label: string; tone: 'ok' | 'wait' | 'draft' | 'removed' }> = {
  approved: { label: 'Approved', tone: 'ok' },
  draft: { label: 'Draft', tone: 'draft' },
  waitingForApproval: { label: 'Waiting for approval', tone: 'wait' },
  removedWhenApproved: { label: 'Removed when approved', tone: 'removed' },
};

/**
 * Words an item status.
 * @param status The server's status value.
 * @returns The label and tone; an unknown status is shown as it is with the draft tone.
 */
export function dataStatusWords(status: string): { label: string; tone: 'ok' | 'wait' | 'draft' | 'removed' } {
  return STATUS_WORDS[status] ?? { label: status, tone: 'draft' };
}

/** The input types in the order the type select offers them, with their words. */
export const PARAMETER_TYPE_OPTIONS: { value: QueryParameterType; label: string }[] = [
  { value: 'integer', label: 'whole number' },
  { value: 'number', label: 'number' },
  { value: 'string', label: 'text' },
  { value: 'boolean', label: 'true or false' },
  { value: 'date', label: 'date' },
  { value: 'date-time', label: 'date and time' },
  { value: 'uuid', label: 'ID' },
];

/**
 * Words an input type.
 * @param type The declared type (integer, number, string, boolean, date, date-time, uuid).
 * @returns The words; an unknown type is shown as it is.
 */
export function parameterTypeWords(type: string): string {
  return PARAMETER_TYPE_OPTIONS.find((o) => o.value === type)?.label ?? type;
}

/** One line of the Checks card: ticked, crossed, or not yet known. */
export interface CheckLine {
  id: 'read' | 'inputs' | 'tables' | 'comments';
  label: string;
  state: 'pass' | 'fail' | 'unknown';
}

/**
 * Builds the four Checks card lines from the latest check.
 * @param result The check result, or null before a check ran (or while it is running).
 * @returns The four lines, in the order of the mockup.
 * @remarks
 * Steps:
 * 1. No result: every line is unknown.
 * 2. Accepted: every line passes.
 * 3. Refused: COMMENT_NOT_ALLOWED crosses the comments line; PARAMETER_NOT_DECLARED and PARAMETER_UNUSED cross the inputs line; every other code (QUERY_NOT_READ_ONLY covers the whole grammar: one statement, no changes, two-part names) crosses the read line and leaves the tables line unknown, because the server does not say which rule failed. Lines the code does not touch are shown as unknown, not as passed, since a refused statement stops at its first problem.
 */
export function checkLines(result: QueryCheckResult | null): CheckLine[] {
  const lines: CheckLine[] = [
    { id: 'read', label: 'One read statement, no changes to data', state: 'unknown' },
    { id: 'inputs', label: 'Only inputs declared below are used', state: 'unknown' },
    { id: 'tables', label: 'Reads only tables and views of this database (two-part names)', state: 'unknown' },
    { id: 'comments', label: 'No comments', state: 'unknown' },
  ];
  if (!result) return lines;
  if (result.accepted) return lines.map((l) => ({ ...l, state: 'pass' as const }));
  const crossed = (id: CheckLine['id']) => lines.map((l) => (l.id === id ? { ...l, state: 'fail' as const } : l));
  switch (result.code) {
    case 'COMMENT_NOT_ALLOWED':
      return crossed('comments');
    case 'PARAMETER_NOT_DECLARED':
    case 'PARAMETER_UNUSED':
      return crossed('inputs');
    default:
      return crossed('read');
  }
}

/** One sentence per check code (the server's own fixed text is the fallback). */
const CHECK_WORDS: Record<string, string> = {
  QUERY_NOT_READ_ONLY: 'The query must be one statement that only reads data: a single SELECT, tables and views written with two-part names, no changes to data.',
  COMMENT_NOT_ALLOWED: 'Comments are not allowed in a query. Remove them.',
  PARAMETER_NOT_DECLARED: 'Every @input in the query must be declared with a type.',
  PARAMETER_UNUSED: 'Every declared input must be used in the query.',
  SQL_TOO_LONG: 'The query is longer than 8,000 characters.',
  SQL_REQUIRED: 'Write the query first.',
};

/**
 * Words a refused check.
 * @param result The check result.
 * @returns One sentence, with the position when the server gave one; empty when the query was accepted.
 */
export function describeCheck(result: QueryCheckResult): string {
  if (result.accepted) return '';
  const base = (result.code && CHECK_WORDS[result.code]) || result.message || 'The query is not within the allowed words.';
  return result.position !== null && result.position !== undefined ? `${base} (near character ${result.position + 1})` : base;
}

/** The sentence for a check refused with 429. */
export const CHECK_RATE_MESSAGE = 'Checking is paused for a moment because the query was checked very often. It continues in a minute.';

/**
 * Words a failure of a data change (save, add tables, remove) or of a query test request.
 * @param e Whatever the client rejected with.
 * @param action A short verb phrase, for example `save this query`.
 * @returns One plain sentence naming what happened and what to do.
 * @remarks Steps: known stable codes get their own sentence; a 400 QUERY_INVALID lists nothing here (the editor shows the check lines); a 403 and a 404 are worded; anything else is a generic sentence (never the server's detail text, which could name an object).
 */
export function describeDataFailure(e: unknown, action: string): string {
  if (!(e instanceof ApiError)) return `Could not ${action}. Check your connection and try again.`;
  switch (e.code) {
    case 'QUERY_INVALID':
      return 'The query is not accepted. Fix the lines crossed in the Checks card and try again.';
    case 'OPERATION_KEY_REUSED':
      return 'That name was used before for a different query. Give this query another name.';
    case 'DISCOVERY_SELECTION_INVALID':
      return 'The tables chosen no longer match the last discovery. Add tables again.';
    case 'DATA_ITEM_REQUIRED':
      return 'The last table or view cannot be removed. A connection needs at least one.';
    case 'CONNECTION_ARCHIVED':
      return 'This connection is archived, so it cannot be changed.';
    case 'DEFINITION_NOT_OWNED':
      return 'This connection uses a shared definition, so its data cannot be changed here.';
    case 'NOT_RELATIONAL':
      return 'This is not a SQL Server connection.';
    case 'CONNECTION_NOT_ACTIVE':
      return 'Query tests run after the connection is approved.';
    case 'QUERY_TEST_RATE_LIMITED':
    case 'TEST_RATE_LIMITED':
      return 'Too many query tests just now. Wait a while and try again.';
    case 'CHECK_RATE_LIMITED':
      return CHECK_RATE_MESSAGE;
    case 'SAMPLE_VALUES_INVALID':
      return 'A test value does not fit its type. Fix the test values and run the test again.';
    case 'SAMPLE_VALUES_TOO_LARGE':
    case 'PARAMETERS_TOO_LARGE':
      return 'The test values are too large. Shorten them and run the test again.';
    default:
      break;
  }
  if (e.status === 429) return 'Too many requests just now. Wait a minute and try again.';
  if (e.status === 409) return 'A test for this connection is already running, or the connection changed. Wait a moment and try again.';
  if (e.status === 403) return `You do not have permission to ${action}.`;
  if (e.status === 404) return 'This connection or item could not be found. Reload the page.';
  if (e.status === 503) return 'The service is not available just now. Try again in a moment.';
  return `Could not ${action}. Try again.`;
}

/** One sentence per outcome code of a finished query test (the server's fixed `message` is used for unknown codes). */
const TEST_OUTCOME_WORDS: Record<string, string> = {
  DB_OBJECT_NOT_FOUND: 'A table, view or column in the query does not exist, or this login cannot read it.',
  DB_CONVERSION_FAILED: 'A value could not be converted to the type the query needs.',
  DB_QUERY_TOO_EXPENSIVE: 'The query is too expensive for a test run.',
  DB_TIMEOUT: 'The server did not answer in time. Try a simpler query.',
  DB_LOGIN_FAILED: 'The server refused the login. Check the login on the connection.',
  DB_UNREACHABLE: 'Could not connect to the server. Check that it is up.',
  DB_PERMISSION_DENIED: 'This login is not allowed to read what the query reads.',
  QUERY_NOT_READ_ONLY: 'The query must be one statement that only reads data.',
  QUERY_TEST_PAYLOAD_MISSING: 'The test could not start. Run it again.',
  AUDIT_UNAVAILABLE: 'The test could not be recorded, so no rows are shown. Try again later.',
};

/**
 * Words the outcome of a finished test that did not return rows.
 * @param outcomeCode The job's outcome code.
 * @param message The server's fixed message for that code, or null.
 * @param expired Whether the job expired.
 * @returns One plain sentence.
 */
export function describeTestOutcome(outcomeCode: string | null, message: string | null, expired: boolean): string {
  if (expired) return 'The result is no longer kept. Run the test again.';
  if (outcomeCode && TEST_OUTCOME_WORDS[outcomeCode]) return TEST_OUTCOME_WORDS[outcomeCode];
  return message && message.trim() !== '' ? message : 'The test did not finish. Run it again.';
}

/** The default input declaration for a name the query uses. */
export function defaultInput(name: string): QueryParameterInput {
  return { name, type: 'string', required: true };
}

/** The server's exact rules for a typed literal (SE-B15), used for the editor's own warning only; the server decides. */
const INTEGER_PATTERN = /^-?[0-9]{1,18}$/;
const NUMBER_PATTERN = /^-?[0-9]{1,29}(\.[0-9]{1,28})?$/;

/**
 * Says whether a literal fits a declared type, using the server's exact text-to-type rules.
 * @param type The declared type (integer, number, boolean or anything else).
 * @param literal The value as typed.
 * @returns True when it fits; false for a literal that would be refused. A value holding a `{{...}}` binding, an empty value and any type with no text rule are never a problem.
 */
export function literalFitsType(type: string, literal: string): boolean {
  if (literal.trim() === '' || /\{\{.*\}\}/.test(literal)) return true;
  if (type === 'integer') return INTEGER_PATTERN.test(literal) && literal.length <= 19;
  if (type === 'number') return NUMBER_PATTERN.test(literal) && literal.length <= 38;
  if (type === 'boolean') return /^(true|false)$/i.test(literal);
  return true;
}
