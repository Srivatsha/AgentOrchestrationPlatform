/**
 * File: ImportSpecPanel.tsx
 * Added 2026-11-19 (build-connection-wizard). Discover option "Import a spec" (REST): an OpenAPI 3 or Postman file from
 * the user's computer (the existing offline file import, read in the browser, at most 2 MiB), or a link to one. A link
 * is fetched by the Runner only (never by this page or the Platform API), under the platform's allowed hosts, with no
 * redirects and no credential; the page waits for the job and words every refusal. Either way the result is a manifest
 * of the spec's read operations, handed up as text; the user then ticks the operations to keep.
 */
import { useEffect, useRef, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { Alert, Button } from '@/shared/ui';
import { FailureAlert, describeFrameworkFailure, type FrameworkFailure } from '../connectorDisplay';
import { IMPORT_LIMIT_BYTES } from '../ImportDialog';
import { describeImportOutcome } from './wizardModel';

/** What an import hands up. */
export interface ImportedSpec {
  manifestJson: string;
  warnings: string[];
  skipped: { name: string; reason: string }[];
}

/** Reads a File as text. */
function readFileText(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : '');
    reader.onerror = () => reject(reader.error);
    reader.readAsText(file);
  });
}

/**
 * The import panel.
 * @param props The saved connection id, the connection name (names the draft the file import makes), the callback that receives the imported manifest, and the poll interval.
 * @returns A file import and an import by link, each with its result or refusal.
 * @remarks
 * Steps:
 * 1. File: refuse above 2 MiB before sending; import it as a Draft definition through the existing file import, then read that draft's manifest. (The file import creates a standalone draft definition; see the report's contract gap.)
 * 2. Link: post the job (400 signed or invalid link, 409 one already open, 429 limit), poll it until Completed, Failed or Expired, and word the outcome code.
 * 3. A Completed job's manifest, with its warnings and skipped operations, goes up through `onImported`.
 */
export function ImportSpecPanel({ connectionId, connectionName, onImported, pollMs = 1500 }: { connectionId: string; connectionName: string; onImported(spec: ImportedSpec): void; pollMs?: number }) {
  const { connectorDefinitionsClient, connectionWizardClient } = useClients();
  const [format, setFormat] = useState<'openapi' | 'postman'>('openapi');
  const [url, setUrl] = useState('');
  const [busy, setBusy] = useState(false);
  const [jobId, setJobId] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [failure, setFailure] = useState<FrameworkFailure | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  // Poll the open link import.
  useEffect(() => {
    if (!jobId) return undefined;
    const handle = window.setTimeout(() => {
      connectionWizardClient
        .getImportJob(jobId)
        .then((job) => {
          if (!alive.current) return;
          if (job.status === 'Completed' && job.manifestJson) {
            setJobId(null);
            setBusy(false);
            onImported({ manifestJson: job.manifestJson, warnings: job.warnings, skipped: job.skipped });
          } else if (job.status === 'Failed' || job.status === 'Expired' || (job.status === 'Completed' && !job.manifestJson)) {
            setJobId(null);
            setBusy(false);
            setMessage(job.status === 'Expired' ? 'No runner picked up the import in time. Try again in a moment.' : describeImportOutcome(job.outcomeCode));
          } else {
            setAttempt((n) => n + 1);
          }
        })
        .catch((e: unknown) => {
          if (!alive.current) return;
          setJobId(null);
          setBusy(false);
          setFailure(describeFrameworkFailure(e, 'read the import'));
        });
    }, pollMs);
    return () => window.clearTimeout(handle);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [jobId, attempt, pollMs, connectionWizardClient]);

  /** Imports the chosen file. */
  async function onFile(file: File | undefined) {
    if (!file) return;
    setFailure(null);
    setMessage(null);
    if (file.size > IMPORT_LIMIT_BYTES) {
      setMessage('That file is larger than 2 MiB, so nothing was imported. Split it or remove what is not needed.');
      return;
    }
    setBusy(true);
    try {
      const text = await readFileText(file);
      const key = `wizard_import_${Math.random().toString(16).slice(2, 10)}`;
      const result = await connectorDefinitionsClient.importFile(format, text, { key, displayName: `Import for ${connectionName}`, description: 'Spec imported by the connection wizard.' });
      const version = await connectorDefinitionsClient.getVersion(result.definitionVersionId);
      if (alive.current) onImported({ manifestJson: version.manifestJson, warnings: result.warnings, skipped: result.skipped });
    } catch (e) {
      if (alive.current) setFailure(describeFrameworkFailure(e, 'import this file'));
    } finally {
      if (alive.current) setBusy(false);
    }
  }

  /** Queues the import by link. */
  async function onLink() {
    setFailure(null);
    setMessage(null);
    setBusy(true);
    try {
      const job = await connectionWizardClient.importByUrl({ format, url: url.trim(), connectionId });
      if (alive.current) setJobId(job.jobId);
    } catch (e) {
      if (alive.current) {
        setBusy(false);
        setFailure(describeFrameworkFailure(e, 'import this link'));
      }
    }
  }

  return (
    <div className="flex flex-col gap-4" data-testid="import-panel">
      <div>
        <label className="field-label" htmlFor="import-format">
          Kind of file
        </label>
        <select id="import-format" className="field-input max-w-xs" value={format} onChange={(e) => setFormat(e.target.value as 'openapi' | 'postman')}>
          <option value="openapi">OpenAPI 3 (JSON or YAML)</option>
          <option value="postman">Postman collection v2.1 (JSON)</option>
        </select>
      </div>
      <div className="flex flex-col gap-1">
        <label className="field-label" htmlFor="import-file">
          Upload a file
        </label>
        <input id="import-file" type="file" accept=".json,.yaml,.yml" disabled={busy} onChange={(e) => void onFile(e.target.files?.[0])} className="text-sm" />
        <p className="text-xs text-ink-muted">Up to 2 MiB. The file is read in your browser and checked offline. Only GET and HEAD operations are kept.</p>
      </div>
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-64 flex-1">
          <label className="field-label" htmlFor="import-url">
            Or a link to a spec
          </label>
          <input id="import-url" className="field-input" type="url" value={url} placeholder="https://api.example.com/openapi.json" onChange={(e) => setUrl(e.target.value)} />
        </div>
        <Button variant="primary" disabled={busy || url.trim() === ''} onClick={() => void onLink()}>
          {jobId ? 'Fetching...' : 'Fetch spec'}
        </Button>
      </div>
      <p className="text-xs text-ink-muted">A link is fetched by the platform's test runner, only from hosts the platform allows, with no redirects and no credential. Signed or credentialed links are not accepted: upload the file instead.</p>
      {jobId && (
        <p role="status" className="text-sm text-ink-soft" data-testid="import-progress">
          Waiting for the test runner to fetch the spec...
        </p>
      )}
      {message && <Alert tone="warning" title="Nothing imported">{message}</Alert>}
      {failure && <FailureAlert failure={failure} />}
    </div>
  );
}
