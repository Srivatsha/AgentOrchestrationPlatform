/**
 * File: ImportDialog.tsx
 * Added 2026-11-18 (build-connector-framework). The import dialog for connector definitions: an OpenAPI 3 document
 * (JSON or YAML), a Postman v2.1 collection or a platform manifest, taken from a file or pasted. The import is offline and
 * lands as a DRAFT; before the user continues the dialog shows what the import found: the connection hint (server URL
 * and auth TYPE, never a value), the operations it skipped with the reason (only GET and HEAD are kept) and the
 * warnings. Nothing is published by importing. A file above 2 MiB is refused here before sending (the server answers
 * 413 too), and every server text is shown as plain text.
 */
import { useId, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ConnectorImportResult, ImportKind } from '@/shared/api/IConnectorFrameworkClient';
import { Alert, Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { FailureAlert, ICON_KEYS, describeFrameworkFailure, type FrameworkFailure } from './connectorDisplay';

/** The server's import size limit (2 MiB). */
export const IMPORT_LIMIT_BYTES = 2 * 1024 * 1024;

/** A key the server accepts for a new definition. */
export const KEY_PATTERN = /^[a-z][a-z0-9_.-]{1,63}$/;

const KIND_LABEL: Record<ImportKind, string> = {
  openapi: 'OpenAPI 3 (JSON or YAML)',
  postman: 'Postman collection v2.1 (JSON)',
  manifest: 'Platform manifest (JSON)',
};

/**
 * Reads a File as text.
 * @param file The chosen file.
 * @returns Its text.
 */
function readFileText(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : '');
    reader.onerror = () => reject(reader.error);
    reader.readAsText(file);
  });
}

/**
 * The import dialog.
 * @param props `existingDefinitionId` adds the import as a new draft of that definition; without it a new definition is made from the key and name typed here. `onOpenDraft` is called with the result when the user continues.
 * @returns The two-step dialog: input, then the result review.
 * @remarks
 * Steps:
 * 1. Choose the kind, then a file or paste the text. A file is read in the browser; nothing is sent until Import.
 * 2. For a new definition a key (lowercase letters, digits, . _ -) and a display name are required.
 * 3. Import sends the text; a failure is shown in the dialog (413, or a 400 with each invalid path as text).
 * 4. On success show the hint, skipped operations and warnings, and offer "Open the draft to review it". Closing instead keeps the draft in the list.
 */
export function ImportDialog({
  existingDefinitionId,
  onOpenDraft,
  onImported,
  onClose,
}: {
  existingDefinitionId?: string;
  onOpenDraft(result: ConnectorImportResult): void;
  /** Called once the server has created the draft, before the user closes the result. */
  onImported?(result: ConnectorImportResult): void;
  onClose(): void;
}) {
  const { connectorDefinitionsClient } = useClients();
  const base = useId();
  const [kind, setKind] = useState<ImportKind>('openapi');
  const [content, setContent] = useState('');
  const [fileName, setFileName] = useState<string | null>(null);
  const [key, setKey] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [iconKey, setIconKey] = useState('generic');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [localProblem, setLocalProblem] = useState<string | null>(null);
  const [result, setResult] = useState<ConnectorImportResult | null>(null);

  const isNew = !existingDefinitionId;
  const keyOk = !isNew || KEY_PATTERN.test(key);
  const canImport = content.trim() !== '' && keyOk && (!isNew || displayName.trim() !== '') && !busy;

  /** Reads the chosen file into the text area. */
  async function onFile(file: File | undefined) {
    setLocalProblem(null);
    if (!file) return;
    if (file.size > IMPORT_LIMIT_BYTES) {
      setLocalProblem('That file is larger than 2 MiB, so it cannot be imported. Split it or remove what is not needed.');
      return;
    }
    setFileName(file.name);
    setContent(await readFileText(file));
  }

  /** Sends the import. */
  async function run() {
    setFailure(null);
    setLocalProblem(null);
    if (new Blob([content]).size > IMPORT_LIMIT_BYTES) {
      setLocalProblem('That text is larger than 2 MiB, so it cannot be imported. Split it or remove what is not needed.');
      return;
    }
    setBusy(true);
    try {
      const target = existingDefinitionId ? { definitionId: existingDefinitionId } : { key, displayName: displayName.trim(), iconKey };
      const imported = await connectorDefinitionsClient.importFile(kind, content, target);
      setResult(imported);
      onImported?.(imported);
    } catch (e) {
      setFailure(describeFrameworkFailure(e, 'import this file'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog title="Import a connector definition" onClose={onClose} widthClass="max-w-2xl">
      {result ? (
        <div className="flex flex-col gap-3" data-testid="import-result">
          <Alert tone="success" title="Imported as a draft">
            Nothing is published yet. Review the draft, then ask a person with publish rights to publish it.
          </Alert>
          <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-1 text-sm" data-testid="import-hint">
            <dt className="text-ink-soft">Server in the file</dt>
            <dd className="font-mono">{result.hint.baseUrl ?? <span className="font-sans text-ink-muted">None named</span>}</dd>
            <dt className="text-ink-soft">Auth type in the file</dt>
            <dd>{result.hint.authType ?? <span className="text-ink-muted">None named</span>}</dd>
          </dl>
          <p className="text-xs text-ink-muted">These are hints only. A credential value is never imported: you name a credential scope on the connection.</p>
          <section aria-label="Skipped operations" data-testid="import-skipped">
            <h4 className="text-sm font-medium text-ink">{`Skipped operations (${result.skipped.length})`}</h4>
            {result.skipped.length === 0 ? (
              <p className="text-sm text-ink-soft">Nothing was skipped.</p>
            ) : (
              <table className="data-table">
                <caption className="sr-only">Operations the import did not keep</caption>
                <thead>
                  <tr>
                    <th scope="col">Operation</th>
                    <th scope="col">Why</th>
                  </tr>
                </thead>
                <tbody>
                  {result.skipped.map((s, i) => (
                    <tr key={`${s.name}-${i}`}>
                      <td className="font-mono text-xs">{s.name}</td>
                      <td>{s.reason}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>
          <section aria-label="Warnings" data-testid="import-warnings">
            <h4 className="text-sm font-medium text-ink">{`Warnings (${result.warnings.length})`}</h4>
            {result.warnings.length === 0 ? (
              <p className="text-sm text-ink-soft">No warnings.</p>
            ) : (
              <ul className="list-disc pl-5 text-sm text-ink-soft">
                {result.warnings.map((w, i) => (
                  <li key={i}>{w}</li>
                ))}
              </ul>
            )}
          </section>
          <div className="flex justify-end gap-2">
            <Button onClick={onClose}>Close</Button>
            <Button variant="primary" onClick={() => onOpenDraft(result)}>
              Open the draft to review it
            </Button>
          </div>
        </div>
      ) : (
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            if (canImport) void run();
          }}
        >
          <div>
            <label className="field-label" htmlFor={`${base}-kind`}>
              File type
            </label>
            <select id={`${base}-kind`} className="field-input" value={kind} onChange={(e) => setKind(e.target.value as ImportKind)}>
              {(Object.keys(KIND_LABEL) as ImportKind[]).map((k) => (
                <option key={k} value={k}>
                  {KIND_LABEL[k]}
                </option>
              ))}
            </select>
          </div>
          {isNew && (
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div>
                <label className="field-label" htmlFor={`${base}-key`}>
                  Key
                </label>
                <input id={`${base}-key`} className="field-input font-mono" value={key} onChange={(e) => setKey(e.target.value)} />
                {key !== '' && !keyOk && <p className="mt-1 text-xs text-danger">Start with a lowercase letter; use lowercase letters, digits, . _ - (2 to 64 characters).</p>}
              </div>
              <div>
                <label className="field-label" htmlFor={`${base}-name`}>
                  Display name
                </label>
                <input id={`${base}-name`} className="field-input" maxLength={200} value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
              </div>
              <div>
                <label className="field-label" htmlFor={`${base}-icon`}>
                  Icon
                </label>
                <select id={`${base}-icon`} className="field-input" value={iconKey} onChange={(e) => setIconKey(e.target.value)}>
                  {ICON_KEYS.map((k) => (
                    <option key={k} value={k}>
                      {k}
                    </option>
                  ))}
                </select>
              </div>
            </div>
          )}
          <div>
            <label className="field-label" htmlFor={`${base}-file`}>
              File
            </label>
            <input id={`${base}-file`} type="file" accept=".json,.yaml,.yml,application/json" className="field-input" onChange={(e) => void onFile(e.target.files?.[0])} />
            {fileName && <p className="mt-1 text-xs text-ink-muted">{`Loaded ${fileName}. You can still edit the text below.`}</p>}
          </div>
          <div>
            <label className="field-label" htmlFor={`${base}-text`}>
              Or paste the text
            </label>
            <textarea id={`${base}-text`} className="field-input font-mono" rows={8} value={content} onChange={(e) => setContent(e.target.value)} />
            <p className="mt-1 text-xs text-ink-muted">Up to 2 MiB. Only GET and HEAD operations are kept; scripts, example values and credential values are dropped.</p>
          </div>
          {localProblem && <Alert tone="warning">{localProblem}</Alert>}
          {failure && <FailureAlert failure={failure} />}
          <div className="flex justify-end gap-2">
            <Button onClick={onClose}>Cancel</Button>
            <Button type="submit" variant="primary" disabled={!canImport}>
              {busy ? 'Importing…' : 'Import as draft'}
            </Button>
          </div>
        </form>
      )}
    </Dialog>
  );
}
