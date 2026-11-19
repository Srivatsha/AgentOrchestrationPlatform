/**
 * File: BrowserEvidence.tsx
 * Added 2026-11-19 (build-browser-engine). The step details view of a browser step's evidence. A browser step records
 * screenshots (and, when the connection turns it on, a Playwright trace) in the artifact store and names them by id only:
 * the output holds `evidence` (ids of failure or per-step screenshots) and `imageRef` (a take_screenshot result), and a
 * failed step's message ends with "Evidence: <id>, <id>.". A screenshot is shown inline as an image, fetched through the
 * authenticated artifact route (the same route and the same project access as every artifact download; the image is a
 * temporary object URL in this tab, never a public link). A trace carries request headers and cookies, so its download is
 * offered to tenant Admins only and is hidden for everyone else; the server enforces the same rule. A 404 covers missing,
 * expired and unreachable evidence alike and is worded that way. The pages the browser saw may hold business data: the
 * evidence is deleted with its run or when retention ends. Secure-text fields are masked in screenshots by the engine.
 */
import { useEffect, useState } from 'react';
import { ApiError } from '@/shared/api/errors';
import { useClients } from '@/shared/api/ClientProvider';
import { Button } from '@/shared/ui';
import { saveBlob } from '@/features/agent-hub/connectors/saveFile';
import { useConnectorAccess } from '@/features/agent-hub/connectors/useConnectorAccess';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const GUID_TEXT = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}';
const EVIDENCE_IN_MESSAGE = new RegExp(`Evidence:\\s*((?:${GUID_TEXT})(?:\\s*,\\s*${GUID_TEXT})*)`);

/** The evidence a step names. */
export interface BrowserEvidenceIds {
  /** Screenshot artifact ids in order of appearance, without duplicates. */
  readonly screenshots: readonly string[];
  /** The trace artifact id, or null. */
  readonly trace: string | null;
}

/**
 * Finds the evidence a browser step names.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the output (then it is not valid JSON and is not read).
 * @param errorMessages The step's attempt error messages.
 * @returns The screenshot ids and trace id found; both empty for a step that is not a browser step.
 * @remarks Steps: read `evidence` (array), `imageRef` and `traceRef` from the output when it parses to an object, keeping only GUIDs; add the ids after "Evidence:" in each error message; lower-case and de-duplicate.
 */
export function findBrowserEvidence(output: string | null, shortened: boolean, errorMessages: readonly (string | null)[]): BrowserEvidenceIds {
  const ids = new Set<string>();
  let trace: string | null = null;
  if (output !== null && !shortened) {
    try {
      const v: unknown = JSON.parse(output);
      if (typeof v === 'object' && v !== null && !Array.isArray(v)) {
        const o = v as Record<string, unknown>;
        if (Array.isArray(o.evidence)) for (const e of o.evidence) if (typeof e === 'string' && GUID.test(e)) ids.add(e.toLowerCase());
        if (typeof o.imageRef === 'string' && GUID.test(o.imageRef)) ids.add(o.imageRef.toLowerCase());
        if (typeof o.traceRef === 'string' && GUID.test(o.traceRef)) trace = o.traceRef.toLowerCase();
      }
    } catch {
      // not JSON: nothing to read
    }
  }
  for (const m of errorMessages) {
    const hit = m ? EVIDENCE_IN_MESSAGE.exec(m) : null;
    if (hit) for (const id of hit[1].split(',')) ids.add(id.trim().toLowerCase());
  }
  return { screenshots: [...ids], trace };
}

/**
 * Words a failed evidence read.
 * @param e Whatever the client rejected with.
 * @returns A plain sentence; a 404 does not say whether the evidence is missing, expired or not yours.
 */
function describeEvidenceFailure(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.kind === 'forbidden') return 'You do not have permission to download artifacts.';
    if (e.kind === 'not-found') return 'This evidence is not available. It may have expired, been deleted with its run, or be outside what you can access.';
    if (e.kind === 'network') return e.message;
  }
  return 'The evidence could not be loaded. Try again.';
}

/**
 * One screenshot, shown inline.
 * @param props The artifact id and its position (for the label).
 * @returns Loading text, the image with a Save button, or the reason there is no image.
 * @remarks Steps: fetch the bytes through the artifact client (bearer token); show them as an object URL; revoke the URL when the component goes away or the id changes; a failure becomes a plain sentence, never a broken image.
 */
function Screenshot({ artifactId, position }: { artifactId: string; position: number }) {
  const { artifactClient } = useClients();
  const [state, setState] = useState<{ status: 'loading' } | { status: 'ready'; url: string; blob: Blob } | { status: 'error'; message: string }>({ status: 'loading' });
  useEffect(() => {
    let cancelled = false;
    let url: string | null = null;
    setState({ status: 'loading' });
    artifactClient
      .download(artifactId)
      .then((blob) => {
        if (cancelled) return;
        url = URL.createObjectURL(blob);
        setState({ status: 'ready', url, blob });
      })
      .catch((e: unknown) => {
        if (!cancelled) setState({ status: 'error', message: describeEvidenceFailure(e) });
      });
    return () => {
      cancelled = true;
      if (url) URL.revokeObjectURL(url);
    };
  }, [artifactClient, artifactId]);

  return (
    <li className="flex flex-col gap-1 rounded-md border border-line p-2" data-testid="browser-screenshot">
      <p className="text-xs text-ink-soft">{`Screenshot ${position}`}</p>
      {state.status === 'loading' && (
        <p className="text-xs text-ink-soft" role="status">
          Loading the screenshot…
        </p>
      )}
      {state.status === 'error' && (
        <p className="text-xs text-warning" role="alert" data-testid="browser-screenshot-error">
          {state.message}
        </p>
      )}
      {state.status === 'ready' && (
        <>
          <img src={state.url} alt={`Browser screenshot ${position} of this step`} className="max-h-72 w-full rounded-sm border border-line object-contain" />
          <div>
            <Button size="sm" variant="secondary" aria-label={`Save screenshot ${position}`} onClick={() => saveBlob(`screenshot-${artifactId}.png`, state.blob)}>
              Save image
            </Button>
          </div>
        </>
      )}
    </li>
  );
}

/**
 * The trace download, for tenant Admins.
 * @param props The trace artifact id.
 * @returns A Download trace button with its own failure line.
 */
function TraceDownload({ artifactId }: { artifactId: string }) {
  const { artifactClient } = useClients();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);

  /** Fetches and saves the trace. */
  async function download() {
    setBusy(true);
    setProblem(null);
    try {
      saveBlob(`trace-${artifactId}.zip`, await artifactClient.download(artifactId));
    } catch (e) {
      setProblem(describeEvidenceFailure(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex flex-col gap-1" data-testid="browser-trace">
      <p className="text-xs text-ink-muted">A Playwright trace of the session. It can hold request headers and cookies, so only tenant Admins can download it. Secure text is never in it.</p>
      <span className="inline-flex flex-wrap items-center gap-2">
        <Button size="sm" disabled={busy} onClick={() => void download()} aria-label="Download trace (Admin only)">
          {busy ? 'Downloading…' : 'Download trace'}
        </Button>
        {problem && (
          <span role="alert" className="text-xs text-danger">
            {problem}
          </span>
        )}
      </span>
    </div>
  );
}

/**
 * The browser evidence section of the step details.
 * @param props The evidence ids found in the step.
 * @returns Nothing when there is no evidence; otherwise the screenshots (inline, needs `artifacts.download`) and, for tenant Admins only, the trace download.
 */
export function BrowserEvidence({ evidence }: { evidence: BrowserEvidenceIds }) {
  const access = useConnectorAccess();
  const showTrace = evidence.trace !== null && access.canSetRetention && access.canDownloadArtifacts;
  if (evidence.screenshots.length === 0 && !showTrace) return null;
  return (
    <section className="flex flex-col gap-2" data-testid="browser-evidence" aria-label="Browser evidence">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Browser evidence</h4>
      <p className="text-xs text-ink-muted">What the browser saw. Fields that hold secure text are masked. Evidence is deleted with its run or when retention ends.</p>
      {evidence.screenshots.length > 0 &&
        (access.canDownloadArtifacts ? (
          <ul className="flex flex-col gap-2">
            {evidence.screenshots.map((id, i) => (
              <Screenshot key={id} artifactId={id} position={i + 1} />
            ))}
          </ul>
        ) : (
          <p className="text-xs text-ink-muted" data-testid="browser-evidence-no-permission">
            Viewing screenshots needs permission to download artifacts.
          </p>
        ))}
      {showTrace && evidence.trace && <TraceDownload artifactId={evidence.trace} />}
    </section>
  );
}
