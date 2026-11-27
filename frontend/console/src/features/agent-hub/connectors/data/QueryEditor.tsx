/**
 * File: QueryEditor.tsx
 * Added 2026-11-27 (build-project-connections-b, B4; mockup screen 8). The query editor of a relational connection's Data tab: a
 * name, "What it returns (for agents)", the query in a plain monospace textarea (no editor library), the inputs the query uses
 * (type in words, required, test value) found by the server's pure check, the Checks card (four lines, ticked or crossed), the
 * tables the query reads, Run test (at most 10 rows, shown as text), the output columns (filled from the test, with a sensitive
 * mark per column) and Cancel / Save. Save writes the connection's Draft; the person then submits the connection for approval
 * with the existing Submit for approval button, and a second person approves it on the Approval tab.
 * Privacy rules (SE-B16): test values and result rows live in component state only, never in the URL, local or session storage,
 * a log or telemetry; they are dropped when the editor closes. Every cell is rendered as text. Editing an approved query says,
 * before saving, that saving makes a new version (D5).
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { DataItem, QueryCheckResult, QueryColumnInput, QueryParameterInput, QueryTestResult } from '@/shared/api/IConnectionDataClient';
import { Alert, Button } from '@/shared/ui';
import { CHECK_RATE_MESSAGE, PARAMETER_TYPE_OPTIONS, checkLines, defaultInput, describeCheck, describeDataFailure, describeTestOutcome, literalFitsType } from './dataWords';
import { useQueryTest } from './useQueryTest';
import { describeRelationalWarnings } from '../wizard/relationalMessages';

/** The warning shown before saving an approved query (D5). */
export const NEW_VERSION_WARNING = 'Saving makes a new version of this query. Projects that picked the old one need a link change, and tools must be regenerated.';

/** The line that warns against secrets in a query (SE-B14). */
export const NO_SECRETS_NOTE = 'Do not put passwords or other secrets in a query; approvers and developers can read it.';

/** The line shown when a test finds a login that can write (SE-B11). */
export const WRITABLE_LOGIN_LINE = 'This login can write. Queries are still read-only, but ask for a read-only login.';

/** The SQL types a declared output column may have (the engine's readable types). */
const COLUMN_TYPES = ['tinyint', 'smallint', 'int', 'bigint', 'bit', 'decimal', 'numeric', 'money', 'smallmoney', 'float', 'real', 'char', 'varchar', 'nchar', 'nvarchar', 'date', 'time', 'datetime', 'datetime2', 'smalldatetime', 'datetimeoffset', 'uniqueidentifier'];

/** The state of one declared input. */
interface InputState {
  type: string;
  required: boolean;
}

/**
 * Reads one cell of a test row for a result column.
 * @param row The row as the server sent it.
 * @param columns The result columns.
 * @param index The column's index in `columns`.
 * @returns The cell text, null for a database null, or undefined when the column is unreadable (its value is never shown).
 * @remarks Steps: an unreadable column has no value; a row as wide as the column list is read by position; a narrower row holds the readable columns only, so the position is counted among them.
 */
function cellOf(row: (string | null)[], columns: QueryTestResult['columns'], index: number): string | null | undefined {
  if (!columns[index].readable) return undefined;
  if (row.length === columns.length) return row[index];
  const readableIndex = columns.slice(0, index).filter((c) => c.readable).length;
  return row[readableIndex];
}

/**
 * The test result block.
 * @param props The result.
 * @returns The summary line, the columns and rows as text, and the writable-login line.
 */
function TestResultView({ result }: { result: QueryTestResult }) {
  const writable = result.writeRights?.loginCanWrite === true;
  const warnings = result.writeRights?.warnings ?? [];
  const finished = result.status === 'Completed' && result.outcomeCode === 'OK' && !result.expired;
  return (
    <div className="flex flex-col gap-2" data-testid="query-test-result">
      {!finished && (
        <Alert tone={result.expired || result.status === 'Expired' ? 'warning' : 'danger'} title="The test did not return rows">
          {describeTestOutcome(result.outcomeCode, result.message, result.expired || result.status === 'Expired')}
        </Alert>
      )}
      {finished && (
        <>
          <p className="text-sm font-semibold text-ink" data-testid="query-test-summary">{`Test result: ${result.rowCount ?? result.rows.length} ${(result.rowCount ?? result.rows.length) === 1 ? 'row' : 'rows'} in ${result.elapsedMs ?? 0} ms`}</p>
          {result.truncated && <p className="text-xs text-ink-muted">Only the first rows are shown.</p>}
          {result.columnsTruncated && <p className="text-xs text-ink-muted">Only the first columns are shown.</p>}
          {result.cellsTruncated && <p className="text-xs text-ink-muted">Long values are cut.</p>}
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table">
              <caption className="sr-only">Test rows</caption>
              <thead>
                <tr>
                  {result.columns.map((c) => (
                    <th key={c.name} scope="col" className="font-mono text-xs">
                      {c.name}
                      <span className="block font-sans text-ink-muted">{c.sqlType}</span>
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {result.rows.length === 0 && (
                  <tr>
                    <td colSpan={Math.max(result.columns.length, 1)} className="text-ink-soft">
                      The query returned no rows.
                    </td>
                  </tr>
                )}
                {result.rows.map((row, r) => (
                  <tr key={r}>
                    {result.columns.map((c, i) => {
                      const cell = cellOf(row, result.columns, i);
                      return (
                        <td key={c.name} className="font-mono text-xs">
                          {cell === undefined ? <span className="font-sans text-ink-muted">(not shown)</span> : cell === null ? <span className="font-sans text-ink-muted">(null)</span> : String(cell)}
                        </td>
                      );
                    })}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
      {writable && (
        <Alert tone="warning" title="Login can write">
          <span data-testid="writable-login-line">{WRITABLE_LOGIN_LINE}</span>
        </Alert>
      )}
      {result.writeRights && result.writeRights.checked === false && warnings.length > 0 && (
        <ul className="list-disc pl-5 text-xs text-ink-soft">
          {describeRelationalWarnings(warnings).map((w) => (
            <li key={w}>{w}</li>
          ))}
        </ul>
      )}
    </div>
  );
}

/**
 * The query editor.
 * @param props The connection, the item being edited (null for a new query), whether tests may run (the connection is approved), the poll and check delays (tests shorten them), and the close and saved callbacks.
 * @returns The editor panel.
 * @remarks
 * Steps:
 * 1. The query text is checked on the server (debounced, pure, no database): the inputs found fill the inputs table, the result drives the Checks card and the reads-from list.
 * 2. Each found input has a type and a required flag; the test value is typed beside it and held in state only.
 * 3. Run test needs an accepted check, a value for every required input and values that fit their types; the result (and the output columns it fills) replaces the earlier one. A change of the query drops the old result.
 * 4. Save needs a name, an accepted check and at least one output column; it sends the query, inputs and columns, never a test value. On success the editor reports and closes; a refusal is worded in place.
 * 5. Cancel and unmounting drop every value and row (they exist only in this component's state).
 */
export function QueryEditor({
  connectionId,
  item,
  canTest,
  pollMs,
  checkDelayMs = 600,
  onClose,
  onSaved,
}: {
  connectionId: string;
  item: DataItem | null;
  canTest: boolean;
  pollMs?: number;
  checkDelayMs?: number;
  onClose(): void;
  onSaved(message: string): void;
}) {
  const { connectionDataClient } = useClients();
  const test = useQueryTest(connectionId, pollMs);
  const [name, setName] = useState(item?.displayName ?? '');
  const [description, setDescription] = useState(item?.description ?? '');
  const [sql, setSql] = useState(item?.sql ?? '');
  const [inputs, setInputs] = useState<Record<string, InputState>>(() => Object.fromEntries((item?.inputs ?? []).map((i) => [i.name, { type: i.type, required: i.required }])));
  const [found, setFound] = useState<string[]>(item?.inputs.map((i) => i.name) ?? []);
  const [columns, setColumns] = useState<QueryColumnInput[]>(item?.columns.map((c) => ({ name: c.name, type: c.type, sensitive: c.sensitive })) ?? []);
  const [values, setValues] = useState<Record<string, string>>({});
  const [check, setCheck] = useState<QueryCheckResult | null>(null);
  const [checking, setChecking] = useState(false);
  const [checkNote, setCheckNote] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [saveFailure, setSaveFailure] = useState<string | null>(null);
  const filledFrom = useRef<QueryTestResult | null>(null);
  const editingApproved = item?.status === 'approved';

  // Check the query text on the server, after a pause in typing, to stay well under the per-minute limit.
  useEffect(() => {
    if (sql.trim() === '') {
      setCheck(null);
      setChecking(false);
      setCheckNote(null);
      setFound([]);
      return undefined;
    }
    setChecking(true);
    let cancelled = false;
    const handle = window.setTimeout(() => {
      connectionDataClient
        .checkQuery(connectionId, { sql })
        .then((r) => {
          if (cancelled) return;
          setCheck(r);
          setCheckNote(null);
          setFound(r.inputsFound);
          setChecking(false);
        })
        .catch((e: unknown) => {
          if (cancelled) return;
          setCheckNote(e instanceof ApiError && (e.status === 429 || e.code === 'CHECK_RATE_LIMITED') ? CHECK_RATE_MESSAGE : 'The query could not be checked just now. Try again in a moment.');
          setChecking(false);
        });
    }, checkDelayMs);
    return () => {
      cancelled = true;
      window.clearTimeout(handle);
    };
  }, [sql, connectionId, connectionDataClient, checkDelayMs]);

  // A finished test fills the output columns from its column schema (readable columns only), keeping the sensitive marks the maker set.
  const testResult = test.result;
  useEffect(() => {
    if (!testResult || filledFrom.current === testResult) return;
    if (testResult.status !== 'Completed' || testResult.outcomeCode !== 'OK' || testResult.expired) return;
    filledFrom.current = testResult;
    setColumns((prev) =>
      testResult.columns
        .filter((c) => c.readable)
        .map((c) => ({ name: c.name, type: c.sqlType.toLowerCase(), sensitive: prev.find((p) => p.name === c.name)?.sensitive === true })),
    );
  }, [testResult]);

  const declared: QueryParameterInput[] = useMemo(
    () => found.map((n) => ({ ...defaultInput(n), ...(inputs[n] ?? {}) })),
    [found, inputs],
  );
  const lines = checkLines(checking ? null : check);
  const accepted = !checking && check?.accepted === true;
  const missingValue = declared.some((p) => p.required && (values[p.name] ?? '').trim() === '');
  const badValue = declared.some((p) => !literalFitsType(p.type, values[p.name] ?? ''));
  const canRun = canTest && accepted && !missingValue && !badValue && !test.running;
  const canSave = name.trim() !== '' && accepted && columns.length > 0 && columns.every((c) => c.name.trim() !== '') && !saving;

  /** Changes the query text and drops the earlier test result (it belonged to the old text). */
  function changeSql(next: string) {
    setSql(next);
    if (test.result) test.clear();
  }

  /** Sets one input's type or required flag. */
  function setInput(n: string, patch: Partial<InputState>) {
    setInputs((prev) => ({ ...prev, [n]: { ...({ type: 'string', required: true } as InputState), ...prev[n], ...patch } }));
  }

  /** Requests a test run with the typed values (sent once, not kept anywhere but this component's state). */
  function runTest() {
    const sampleValues: Record<string, string | null> = {};
    for (const p of declared) sampleValues[p.name] = (values[p.name] ?? '').trim() === '' ? null : values[p.name];
    const sensitive = columns.filter((c) => c.sensitive).map((c) => ({ name: c.name, sensitive: true as const }));
    void test.start({ sql, parameters: declared, sampleValues, ...(sensitive.length > 0 ? { columns: sensitive } : {}) });
  }

  /** Saves the query into the Draft. */
  async function save() {
    setSaving(true);
    setSaveFailure(null);
    try {
      const result = await connectionDataClient.saveQuery(connectionId, {
        ...(item ? { key: item.key } : {}),
        displayName: name.trim(),
        description: description.trim(),
        sql,
        parameters: declared,
        columns: columns.map((c) => ({ name: c.name.trim(), type: c.type, ...(c.sensitive ? { sensitive: true } : {}) })),
      });
      onSaved(
        result.replacedKey
          ? `Saved to the draft as a new version of the query. The old one is removed when the connection is approved. Submit the connection for approval at the top of the page.`
          : 'Saved to the draft. Submit the connection for approval at the top of the page; a second person approves it on the Approval tab.',
      );
    } catch (e) {
      setSaveFailure(describeDataFailure(e, 'save this query'));
    } finally {
      setSaving(false);
    }
  }

  return (
    <section aria-label="Query editor" className="flex flex-col gap-4 rounded-md border border-line bg-surface p-4" data-testid="query-editor">
      <header>
        <h3 className="font-display text-lg font-semibold text-ink">{item ? 'Edit a query' : 'Write a query'}</h3>
        <p className="text-sm text-ink-soft">A query reads data with named inputs. Agents and workflow steps fill the inputs; the login of this connection runs it, read-only.</p>
      </header>

      {editingApproved && (
        <Alert tone="warning" title="This is an approved query">
          <span data-testid="new-version-warning">{NEW_VERSION_WARNING}</span>
        </Alert>
      )}

      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <div>
          <label className="field-label" htmlFor="query-name">
            Name
          </label>
          <input id="query-name" className="field-input" maxLength={200} value={name} onChange={(e) => setName(e.target.value)} />
        </div>
        <div>
          <label className="field-label" htmlFor="query-description">
            What it returns (for agents)
          </label>
          <input id="query-description" className="field-input" maxLength={2000} value={description} onChange={(e) => setDescription(e.target.value)} />
        </div>
      </div>

      <div>
        <label className="field-label" htmlFor="query-sql">
          Query
        </label>
        <textarea
          id="query-sql"
          className="field-input font-mono text-xs"
          rows={8}
          maxLength={8000}
          spellCheck={false}
          autoComplete="off"
          value={sql}
          onChange={(e) => changeSql(e.target.value)}
          aria-describedby="query-sql-note"
        />
        <p id="query-sql-note" className="mt-1 text-xs text-ink-muted" data-testid="no-secrets-note">
          {NO_SECRETS_NOTE}
        </p>
      </div>

      <div className="flex flex-col gap-2" data-testid="inputs-found">
        <h4 className="text-sm font-semibold text-ink">Inputs found in the query</h4>
        {found.length === 0 ? (
          <p className="text-sm text-ink-soft">None yet. Write @name in the query to add an input.</p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line">
            <table className="data-table">
              <caption className="sr-only">Inputs found in the query</caption>
              <thead>
                <tr>
                  <th scope="col">Input</th>
                  <th scope="col">Type</th>
                  <th scope="col">Required</th>
                  <th scope="col">Test value</th>
                </tr>
              </thead>
              <tbody>
                {declared.map((p) => {
                  const fits = literalFitsType(p.type, values[p.name] ?? '');
                  return (
                    <tr key={p.name}>
                      <td className="font-mono text-xs">{`@${p.name}`}</td>
                      <td>
                        <select aria-label={`Type of ${p.name}`} value={p.type} onChange={(e) => setInput(p.name, { type: e.target.value })}>
                          {PARAMETER_TYPE_OPTIONS.map((o) => (
                            <option key={o.value} value={o.value}>
                              {o.label}
                            </option>
                          ))}
                        </select>
                      </td>
                      <td>
                        <input type="checkbox" aria-label={`${p.name} is required`} checked={p.required} onChange={(e) => setInput(p.name, { required: e.target.checked })} />
                      </td>
                      <td>
                        <input
                          className="field-input"
                          aria-label={`Test value for ${p.name}`}
                          autoComplete="off"
                          spellCheck={false}
                          value={values[p.name] ?? ''}
                          onChange={(e) => setValues((prev) => ({ ...prev, [p.name]: e.target.value }))}
                        />
                        {!fits && (
                          <p role="alert" className="mt-1 text-xs text-danger">
                            {`This is not a ${PARAMETER_TYPE_OPTIONS.find((o) => o.value === p.type)?.label ?? p.type}.`}
                          </p>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>

      <div className="flex flex-col gap-1 rounded-md bg-section-head p-3" data-testid="checks-card">
        <h4 className="text-sm font-semibold text-ink">Checks</h4>
        <ul className="flex flex-col gap-0.5 text-sm">
          {lines.map((l) => (
            <li key={l.id} data-check={l.id} data-state={l.state} className={l.state === 'fail' ? 'font-medium text-danger' : 'text-ink'}>
              <span aria-hidden="true">{l.state === 'pass' ? '✓ ' : l.state === 'fail' ? '✗ ' : '– '}</span>
              <span className="sr-only">{l.state === 'pass' ? 'Passed: ' : l.state === 'fail' ? 'Failed: ' : 'Not checked yet: '}</span>
              {l.label}
            </li>
          ))}
        </ul>
        {checking && (
          <p role="status" className="text-xs text-ink-muted">
            Checking...
          </p>
        )}
        {!checking && check && !check.accepted && (
          <p role="alert" className="text-sm text-danger" data-testid="check-message">
            {describeCheck(check)}
          </p>
        )}
        {checkNote && (
          <p role="status" className="text-xs text-ink-muted">
            {checkNote}
          </p>
        )}
        {accepted && check && (
          <div data-testid="reads-from" className="mt-1 text-sm">
            <span className="text-xs font-semibold uppercase tracking-wide text-ink-muted">Reads from</span>
            <ul className="flex flex-wrap gap-2">
              {check.readsFrom.length === 0 ? <li className="text-ink-soft">No table found.</li> : check.readsFrom.map((r) => <li key={r} className="rounded-sm bg-surface-2 px-2 py-0.5 font-mono text-xs">{r}</li>)}
            </ul>
          </div>
        )}
      </div>

      <div className="flex flex-col gap-2">
        <div className="flex flex-wrap items-center gap-2">
          <Button disabled={!canRun} onClick={runTest}>
            {test.running ? 'Running...' : 'Run test'}
          </Button>
          {canTest ? (
            <span className="text-xs text-ink-muted" data-testid="tested-with-line">
              Tested with this connection&apos;s approved login.
            </span>
          ) : (
            <span className="text-xs text-ink-muted" data-testid="test-after-approval">
              Query tests run after the connection is approved.
            </span>
          )}
        </div>
        {canTest && accepted && missingValue && <p className="text-xs text-ink-muted">Give a test value for every required input to run the test.</p>}
        {test.failure && (
          <Alert tone="danger" title="Not done">
            {test.failure}
          </Alert>
        )}
        {test.running && (
          <p role="status" className="text-sm text-ink-soft">
            Waiting for the test to finish...
          </p>
        )}
        {test.result && !test.running && <TestResultView result={test.result} />}
      </div>

      <div className="flex flex-col gap-2" data-testid="output-columns">
        <h4 className="text-sm font-semibold text-ink">Output columns</h4>
        <p className="text-xs text-ink-muted">Filled from the test. Mark a column sensitive to hide its values in test results and from agents; run the test again to see it masked.</p>
        {columns.length === 0 ? (
          <p className="text-sm text-ink-soft">None yet. Run the test to fill them, or add them by hand.</p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line">
            <table className="data-table">
              <caption className="sr-only">Output columns</caption>
              <thead>
                <tr>
                  <th scope="col">Column</th>
                  <th scope="col">Type</th>
                  <th scope="col">Sensitive</th>
                  <th scope="col">
                    <span className="sr-only">Remove</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {columns.map((c, i) => (
                  <tr key={i}>
                    <td>
                      <input className="field-input font-mono text-xs" aria-label={`Name of output column ${i + 1}`} value={c.name} onChange={(e) => setColumns(columns.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)))} />
                    </td>
                    <td>
                      <select aria-label={`Type of ${c.name || `output column ${i + 1}`}`} value={c.type} onChange={(e) => setColumns(columns.map((x, j) => (j === i ? { ...x, type: e.target.value } : x)))}>
                        {(COLUMN_TYPES.includes(c.type) ? COLUMN_TYPES : [c.type, ...COLUMN_TYPES]).map((t) => (
                          <option key={t} value={t}>
                            {t}
                          </option>
                        ))}
                      </select>
                    </td>
                    <td>
                      <input type="checkbox" aria-label={`${c.name || `Output column ${i + 1}`} is sensitive`} checked={c.sensitive === true} onChange={(e) => setColumns(columns.map((x, j) => (j === i ? { ...x, sensitive: e.target.checked } : x)))} />
                    </td>
                    <td>
                      <Button size="sm" variant="ghost" aria-label={`Remove output column ${c.name || i + 1}`} onClick={() => setColumns(columns.filter((_, j) => j !== i))}>
                        Remove
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <div>
          <Button size="sm" variant="ghost" onClick={() => setColumns([...columns, { name: '', type: 'nvarchar' }])}>
            Add an output column
          </Button>
        </div>
      </div>

      {saveFailure && (
        <Alert tone="danger" title="Not saved">
          <span data-testid="save-failure">{saveFailure}</span>
        </Alert>
      )}
      <div className="flex flex-wrap items-center justify-end gap-2">
        {!canSave && !saving && <span className="text-xs text-ink-muted">{name.trim() === '' ? 'Give the query a name.' : !accepted ? 'The checks above must pass.' : 'Add at least one output column.'}</span>}
        <Button onClick={onClose}>Cancel</Button>
        <Button variant="primary" disabled={!canSave} onClick={() => void save()}>
          {saving ? 'Saving...' : 'Save to the draft'}
        </Button>
      </div>
    </section>
  );
}
