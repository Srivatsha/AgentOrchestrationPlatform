/**
 * File: browserAdapter.ts
 * Added 2026-11-26 (build-browser-connection-wizard, part B). The Browser (website) adapter of the connection wizard. A Browser
 * connection has a start URL, how the browser is shared (one per run or one per step), the evidence it keeps and whether it
 * accepts downloads. The Details form is still drawn from the type's schema; this adapter words the labels in plain language,
 * groups the three evidence switches, checks the start URL (no query string: the server refuses one with BASE_URL_QUERY),
 * maps the values to the save body's `browser` block, maps a stored Draft back to form values (the start URL is the revision's
 * base URL, the other five are its parameters), and words the Review rows. There is no auth type, no operations and no Discover
 * (decision B: agents use the connection through the Web Navigator template). The login is a scope NAME picked in Sign-in.
 */
import type { BrowserDetails } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionTypeAdapter } from './typeAdapters';
import type { DetailsValues } from './wizardModel';

/** The three evidence switches, in order, with their plain labels. */
export const EVIDENCE_FIELDS: readonly { name: string; label: string }[] = [
  { name: 'screenshotOnFailure', label: 'Screenshot when a step fails' },
  { name: 'screenshotPerStep', label: 'Screenshot after every step' },
  { name: 'trace', label: 'Record a trace' },
];

const LABELS: Record<string, string> = {
  startUrl: 'Start URL',
  sessionMode: 'Browser per',
  acceptDownloads: 'Accept downloads',
  ...Object.fromEntries(EVIDENCE_FIELDS.map((e) => [e.name, e.label])),
};

/**
 * Words a session mode value.
 * @param mode perRun or perNode.
 * @returns "One per step" for perNode, else "One per run".
 */
export function sessionModeText(mode: string | null | undefined): string {
  return mode === 'perNode' ? 'One per step' : 'One per run';
}

/**
 * Reads a "true" or "false" form value.
 * @param values The Details values.
 * @param name The field name.
 * @returns True only for the text "true".
 */
function flag(values: DetailsValues, name: string): boolean {
  return (values[name] ?? '').trim() === 'true';
}

/** The Browser adapter. */
export const browserAdapter: ConnectionTypeAdapter<BrowserDetails> = {
  engine: 'Browser',
  scopeTargetType: 'Browser',
  noScopeLabel: 'No sign-in',
  detailFieldNames: ['startUrl', 'sessionMode', 'screenshotOnFailure', 'screenshotPerStep', 'trace', 'acceptDownloads'],
  credentialNoun: 'login',
  noCredentialText: 'No sign-in (the start page is public)',
  detailsNote: 'A Browser connection lets an agent open a website in a browser that the platform runs. The browser starts on the start page below.',
  skipsDiscover: true,
  hidesReads: true,
  reviewNote: {
    title: 'How agents use it',
    text: 'Agents use this connection through the Web Navigator template and the browser actions. After you submit, a second person with publish rights approves it. Until then it is a draft and nothing can use it.',
  },

  /**
   * Says whether a field shows.
   * @returns True for every field: the whole schema is the Browser form (the login moves to the Sign-in step).
   */
  isFieldVisible() {
    return true;
  },

  /**
   * Words a label.
   * @param fieldName The form field.
   * @param label The schema's label.
   * @returns The plain label for a known field, else the schema's.
   */
  fieldLabel(fieldName, label) {
    return LABELS[fieldName] ?? label;
  },

  /**
   * Words a select option.
   * @param fieldName The form field.
   * @param option The option value.
   * @returns "One per run" or "One per step" for the session mode, else the value.
   */
  optionLabel(fieldName, option) {
    return fieldName === 'sessionMode' ? sessionModeText(option) : option;
  },

  /**
   * Names the group a field sits in.
   * @param fieldName The form field.
   * @returns "Evidence" for the three evidence switches, else null.
   */
  fieldGroup(fieldName) {
    return EVIDENCE_FIELDS.some((e) => e.name === fieldName) ? 'Evidence' : null;
  },

  /**
   * Extra checks.
   * @param values The values.
   * @returns A problem when the start URL has a query string or a # part (the server refuses a query with BASE_URL_QUERY).
   */
  validate(values) {
    const problems: Record<string, string> = {};
    const raw = (values.startUrl ?? '').trim();
    if (raw !== '') {
      if (raw.includes('?')) problems.startUrl = 'The start URL cannot have a query string (the part after ?). Use the address of the page without it.';
      else if (raw.includes('#')) problems.startUrl = 'The start URL cannot have a # part. Use the address of the page without it.';
    }
    return problems;
  },

  /**
   * Builds the typed details.
   * @param values The values.
   * @returns The browser block: session mode defaults to perRun; a switch is true only when ticked.
   */
  toDetails(values) {
    return {
      startUrl: (values.startUrl ?? '').trim(),
      sessionMode: (values.sessionMode ?? '').trim() === 'perNode' ? 'perNode' : 'perRun',
      screenshotOnFailure: flag(values, 'screenshotOnFailure'),
      screenshotPerStep: flag(values, 'screenshotPerStep'),
      trace: flag(values, 'trace'),
      acceptDownloads: flag(values, 'acceptDownloads'),
    };
  },

  /**
   * Builds the save body's type-specific members.
   * @param values The values.
   * @returns The `browser` block only: no base URL, parameters, operations or manifest (the server builds them).
   */
  toSaveBody(values) {
    return { browser: browserAdapter.toDetails(values) };
  },

  /**
   * Maps stored details to form values.
   * @param d The details.
   * @returns Text values ("true" or "false" for a switch).
   */
  fromDetails(d) {
    return {
      startUrl: d.startUrl,
      sessionMode: d.sessionMode === 'perNode' ? 'perNode' : 'perRun',
      screenshotOnFailure: String(d.screenshotOnFailure),
      screenshotPerStep: String(d.screenshotPerStep),
      trace: String(d.trace),
      acceptDownloads: String(d.acceptDownloads),
    };
  },

  /**
   * The Review rows.
   * @param values The values.
   * @returns Start page, how the browser is shared, the evidence kept and downloads, in words.
   */
  reviewRows(values: DetailsValues) {
    const d = browserAdapter.toDetails(values);
    const kept = EVIDENCE_FIELDS.filter((e) => flag(values, e.name)).map((e) => e.label.toLowerCase());
    return [
      ['Start page', d.startUrl],
      ['Browser per', sessionModeText(d.sessionMode)],
      ['Evidence', kept.length === 0 ? 'None kept' : kept.join(', ')],
      ['Downloads', d.acceptDownloads ? 'Accepted' : 'Not accepted'],
    ];
  },
};

/**
 * Rebuilds the Browser form values of a saved Draft revision.
 * @param baseUrl The revision's base URL (the start URL).
 * @param parametersJson The revision's parameters text (the five browser keys).
 * @returns The form values; an unreadable parameters text gives the defaults.
 * @remarks Steps: parse the parameters (a failure means defaults); take sessionMode and the four flags with the schema defaults for missing keys; the start URL is the base URL.
 */
export function browserValuesFromRevision(baseUrl: string, parametersJson: string): DetailsValues {
  let p: Record<string, unknown> = {};
  try {
    const parsed: unknown = JSON.parse(parametersJson || '{}');
    if (typeof parsed === 'object' && parsed !== null) p = parsed as Record<string, unknown>;
  } catch {
    p = {};
  }
  const bool = (key: string, dflt: boolean) => (typeof p[key] === 'boolean' ? (p[key] as boolean) : dflt);
  return browserAdapter.fromDetails({
    startUrl: baseUrl,
    sessionMode: p.sessionMode === 'perNode' ? 'perNode' : 'perRun',
    screenshotOnFailure: bool('screenshotOnFailure', true),
    screenshotPerStep: bool('screenshotPerStep', false),
    trace: bool('trace', false),
    acceptDownloads: bool('acceptDownloads', false),
  });
}
