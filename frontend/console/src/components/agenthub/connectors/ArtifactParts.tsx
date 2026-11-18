/**
 * File: ArtifactParts.tsx
 * Added 2026-11-18 (build-connector-framework). The Console side of the artifact store. A large tool result is written
 * to an artifact and the step shows only a summary with an `artifactId`; this file offers (1) `ArtifactLinks`, which finds
 * artifact ids in a step's output text and shows a Download control for each, (2) `ArtifactDownloadButton`, which
 * downloads through the client (an attachment; the file is named from the id only) and respects `artifacts.download`, and
 * (3) `ArtifactRetentionSetting`, the tenant retention in days (1 to 365) for tenant administrators. The server decides
 * access: a 404 covers missing, expired and unreachable artifacts alike and the wording does not say which. The model
 * never reads the store directly; this is for people.
 */
import { useState } from 'react';
import { ApiError } from '../../../api/errors';
import { useClients } from '../../../clients/ClientProvider';
import { Alert, Button } from '../../ui';
import { HubLoadNotice } from '../HubParts';
import { useHubLoad } from '../useHubLoad';
import { saveBlob } from './saveFile';
import { useConnectorAccess } from './useConnectorAccess';

/** Matches `"artifactId": "<guid>"` (an agent step's tool result) or `"artifactRef": "<guid>"` (a Run tool step's result envelope) in a step output, including text cut short by the Gateway. */
const ARTIFACT_ID = /"artifact(?:Id|Ref)"\s*:\s*"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})"/g;

/**
 * Finds the artifact ids named in a step's output.
 * @param text The step output text (JSON, possibly shortened), or null.
 * @returns The distinct ids in order of appearance.
 */
export function findArtifactIds(text: string | null | undefined): string[] {
  if (!text) return [];
  const ids = new Set<string>();
  for (const m of text.matchAll(ARTIFACT_ID)) ids.add(m[1].toLowerCase());
  return [...ids];
}

/**
 * Words a failed download.
 * @param e Whatever the client rejected with.
 * @returns A plain sentence; a 404 does not say whether the artifact is missing, expired or not yours.
 */
function describeDownloadFailure(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.kind === 'forbidden') return 'You do not have permission to download artifacts.';
    if (e.kind === 'not-found') return 'This artifact is not available. It may have expired, been deleted with its run, or be outside what you can access.';
    if (e.kind === 'network') return e.message;
  }
  return 'The download failed. Nothing was saved. Try again.';
}

/**
 * A download button for one artifact.
 * @param props The artifact id.
 * @returns A Download button (or a muted note without `artifacts.download`) with its own failure line.
 * @remarks Steps: without the permission show a note instead of the button; otherwise fetch the attachment through the client and hand it to the browser as `artifact-<id>.json`; a failure is shown beside the button.
 */
export function ArtifactDownloadButton({ artifactId }: { artifactId: string }) {
  const { artifactClient } = useClients();
  const access = useConnectorAccess();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  if (!access.canDownloadArtifacts) {
    return <span className="text-xs text-ink-muted">Downloading the full result needs permission to download artifacts.</span>;
  }

  /** Fetches and saves the artifact. */
  async function download() {
    setBusy(true);
    setProblem(null);
    try {
      saveBlob(`artifact-${artifactId}.json`, await artifactClient.download(artifactId));
    } catch (e) {
      setProblem(describeDownloadFailure(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <Button size="sm" disabled={busy} onClick={() => void download()} aria-label={`Download artifact ${artifactId}`}>
        {busy ? 'Downloading…' : 'Download full result'}
      </Button>
      {problem && (
        <span role="alert" className="text-xs text-danger">
          {problem}
        </span>
      )}
    </span>
  );
}

/**
 * Download controls for the artifacts a step output names.
 * @param props The step output text.
 * @returns Nothing when the output names no artifact; otherwise one row per artifact with a Download control.
 */
export function ArtifactLinks({ text }: { text: string | null | undefined }) {
  const ids = findArtifactIds(text);
  if (ids.length === 0) return null;
  return (
    <section className="flex flex-col gap-1" data-testid="artifact-links" aria-label="Artifacts">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Large result stored as a file</h4>
      <p className="text-xs text-ink-muted">The model saw a summary and a sample. The full result is an artifact; it is deleted with its run or when retention ends.</p>
      <ul className="flex flex-col gap-1">
        {ids.map((id) => (
          <li key={id} className="flex flex-wrap items-center gap-2">
            <span className="font-mono text-xs">{id}</span>
            <ArtifactDownloadButton artifactId={id} />
          </li>
        ))}
      </ul>
    </section>
  );
}

/**
 * The tenant artifact retention setting.
 * @returns Nothing for anyone but tenant administrators; otherwise the days field with Save.
 * @remarks
 * Steps:
 * 1. Only holders of `personas.manage` (tenant administrators) see this; the route is theirs only.
 * 2. Load the current days; a 403 or other failure has its own state.
 * 3. Save accepts a whole number from 1 to 365; lowering it makes older artifacts unreadable and they are purged.
 */
export function ArtifactRetentionSetting() {
  const access = useConnectorAccess();
  if (!access.canSetRetention) return null;
  return <RetentionForm />;
}

/** The loaded retention form (split out so the load runs only for administrators). */
function RetentionForm() {
  const { artifactClient } = useClients();
  const { state, reload } = useHubLoad(() => artifactClient.getRetentionDays(), [artifactClient]);
  return (
    <section aria-label="Artifact retention" className="flex flex-col gap-2 rounded-md border border-line bg-surface p-3">
      <h3 className="font-display text-lg font-semibold text-ink">Artifact retention</h3>
      <HubLoadNotice loading={state.status === 'loading'} error={state.status === 'error' ? state.error : null} noun="the retention setting" onRetry={reload} />
      {state.status === 'ready' && <RetentionField initial={state.data} />}
    </section>
  );
}

/**
 * The days field and Save.
 * @param props The current retention.
 * @returns A labelled number field, Save, and the outcome line.
 */
function RetentionField({ initial }: { initial: number }) {
  const { artifactClient } = useClients();
  const [days, setDays] = useState(String(initial));
  const [saved, setSaved] = useState<number>(initial);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ tone: 'success' | 'danger'; text: string } | null>(null);
  const n = Number(days);
  const valid = /^\d+$/.test(days.trim()) && n >= 1 && n <= 365;

  /** Saves the new retention. */
  async function save() {
    setBusy(true);
    setMessage(null);
    try {
      await artifactClient.setRetentionDays(n);
      setSaved(n);
      setMessage({ tone: 'success', text: `Retention is now ${n} day${n === 1 ? '' : 's'}.` });
    } catch (e) {
      setMessage({ tone: 'danger', text: e instanceof ApiError && e.kind === 'forbidden' ? 'You do not have permission to change the retention.' : 'Could not save the retention. Nothing was changed.' });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor="retention-days">
            Keep artifacts for (days, 1 to 365)
          </label>
          <input id="retention-days" className="field-input w-32" inputMode="numeric" value={days} onChange={(e) => setDays(e.target.value)} />
        </div>
        <Button variant="primary" disabled={busy || !valid || n === saved} onClick={() => void save()}>
          Save retention
        </Button>
      </div>
      {days !== '' && !valid && <p className="text-xs text-danger">Enter a whole number from 1 to 365.</p>}
      <p className="text-xs text-ink-muted">Applies to every project in the tenant. Lowering it makes older artifacts unreadable straight away; they are then purged. Artifacts are also deleted with their run.</p>
      {message && <Alert tone={message.tone}>{message.text}</Alert>}
    </div>
  );
}
