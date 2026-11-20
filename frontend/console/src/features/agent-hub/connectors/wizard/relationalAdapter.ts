/**
 * File: relationalAdapter.ts
 * Added 2026-11-19 (build-connection-wizard part B). The SQL Server (Relational engine) adapter: it shows the custom cost
 * limit only when the cost guard is Custom, tags the trust flag "Development only", checks the port and the limit, maps the
 * Details values to the save body's `relational` block (and `discovery` after Discover), maps a stored details record back to
 * form values, and words the Review rows. There is no user, password or connection string anywhere: the login is the vault's,
 * picked by scope NAME in the form.
 */
import type { RelationalDetails } from '@/shared/api/IConnectionWizardClient';
import type { ConnectionTypeAdapter } from './typeAdapters';
import type { DetailsValues } from './wizardModel';

/**
 * Words the cost guard for the Review step.
 * @param d The details.
 * @returns A plain sentence for Off, Custom or Default.
 */
function guardText(d: RelationalDetails): string {
  if (d.costGuardMode === 'Off') return 'Off (no limit on expensive queries; the approver is asked to confirm this)';
  if (d.costGuardMode === 'Custom') return `Custom limit of ${d.costGuardLimit ?? '?'} (approved with the connection)`;
  return 'Default (the platform limit refuses very expensive queries)';
}

/** The SQL Server adapter. */
export const relationalAdapter: ConnectionTypeAdapter<RelationalDetails> = {
  engine: 'Relational',
  scopeTargetType: 'Relational',
  noScopeLabel: 'None (choose a login before Test)',
  detailFieldNames: ['server', 'port', 'database', 'encryptMode', 'trustServerCertificate', 'readIntent', 'costGuardMode', 'costGuardLimit'],

  /**
   * Says whether a field shows.
   * @param fieldName The form field.
   * @param values The current values.
   * @returns False only for the custom cost limit while the guard is not Custom.
   */
  isFieldVisible(fieldName, values) {
    return fieldName !== 'costGuardLimit' || values.costGuardMode === 'Custom';
  },

  /**
   * Tags the trust flag.
   * @param fieldName The form field.
   * @param label The schema's label.
   * @returns The label with "(Development only)" for the trust flag, else unchanged.
   */
  fieldLabel(fieldName, label) {
    return fieldName === 'trustServerCertificate' ? `${label} (Development only)` : label;
  },

  /**
   * Extra checks.
   * @param values The values.
   * @returns A problem for a port outside 1 to 65535, a missing or out-of-range custom limit.
   */
  validate(values) {
    const problems: Record<string, string> = {};
    const port = (values.port ?? '').trim();
    if (port !== '' && (!Number.isInteger(Number(port)) || Number(port) < 1 || Number(port) > 65535)) problems.port = 'Port must be a whole number from 1 to 65535.';
    if (values.costGuardMode === 'Custom') {
      const limit = (values.costGuardLimit ?? '').trim();
      const n = Number(limit);
      if (limit === '' || !Number.isInteger(n) || n < 1 || n > 10000) problems.costGuardLimit = 'A custom cost limit must be a whole number from 1 to 10,000.';
    }
    return problems;
  },

  /**
   * Builds the typed details.
   * @param values The values.
   * @returns The details; the limit is sent only for Custom.
   */
  toDetails(values) {
    const mode = (values.costGuardMode ?? '').trim() || 'Default';
    return {
      server: (values.server ?? '').trim(),
      port: Number((values.port ?? '').trim() || 1433),
      database: (values.database ?? '').trim(),
      encryptMode: (values.encryptMode ?? '').trim() || 'Mandatory',
      trustServerCertificate: values.trustServerCertificate === 'true',
      readIntent: values.readIntent !== 'false',
      costGuardMode: mode,
      costGuardLimit: mode === 'Custom' ? Number((values.costGuardLimit ?? '').trim()) : null,
    };
  },

  /**
   * Builds the save body's type-specific members.
   * @param values The values.
   * @param discovery The finished Discover job and ticked keys, or null before Discover.
   * @returns `relational` always; `discovery` only when at least one key is ticked.
   */
  toSaveBody(values, discovery) {
    const body: { relational: RelationalDetails; discovery?: { jobId: string; keys: string[] } } = { relational: relationalAdapter.toDetails(values) };
    if (discovery && discovery.keys.length > 0) body.discovery = { jobId: discovery.jobId, keys: discovery.keys };
    return body;
  },

  /**
   * Maps a stored record to form values.
   * @param d The details.
   * @returns Text values (a boolean is "true" or "false").
   */
  fromDetails(d) {
    return {
      server: d.server,
      port: String(d.port),
      database: d.database,
      encryptMode: d.encryptMode,
      trustServerCertificate: d.trustServerCertificate ? 'true' : 'false',
      readIntent: d.readIntent ? 'true' : 'false',
      costGuardMode: d.costGuardMode,
      costGuardLimit: d.costGuardLimit === null ? '' : String(d.costGuardLimit),
    };
  },

  /**
   * The Review rows.
   * @param values The values.
   * @returns Server and port, database, encryption, intent and cost guard in words.
   */
  reviewRows(values: DetailsValues) {
    const d = relationalAdapter.toDetails(values);
    return [
      ['Server', `${d.server}:${d.port}`],
      ['Database', d.database],
      ['Encryption', d.trustServerCertificate ? `${d.encryptMode} (the server certificate is trusted without checks: Development only)` : d.encryptMode],
      ['Reads from', d.readIntent ? 'A read-only replica where the server offers one' : 'The main server'],
      ['Query cost limit', guardText(d)],
    ];
  },
};
