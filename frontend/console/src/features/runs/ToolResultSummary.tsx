/**
 * File: ToolResultSummary.tsx
 * Added 2026-11-18 (build-run-tool-step). The step details view of a Run tool step's result envelope
 * `{ summary: { rowCount, columns?, artifactUnavailable? }, sample, artifactRef, truncated, rowCount }`: how many records the
 * tool returned, whether the cap cut some (`truncated`), the columns of a large result, and, when the full result was stored as
 * an artifact, the "Download full result" control (the same download control the connector framework uses; it needs
 * `artifacts.download`). The envelope is recognised by its shape, so no node type is passed in. An output that is shortened,
 * redacted or not an envelope is not handled here (the caller falls back to the plain artifact links).
 */
import { ArtifactDownloadButton } from '@/features/agent-hub/connectors/ArtifactParts';

/** What the step details need from a result envelope. */
export interface ToolResultEnvelope {
  readonly rowCount: number;
  readonly truncated: boolean;
  readonly columns: readonly string[];
  readonly artifactRef: string | null;
  readonly artifactUnavailable: boolean;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * Reads a Run tool result envelope out of a step's output text.
 * @param output The step output text (redacted JSON), or null.
 * @param shortened True when the Gateway cut the text, which is then not valid JSON and is never read.
 * @returns The envelope, or null when the text is absent, shortened, not JSON, or not shaped like an envelope (a `summary` object with a numeric `rowCount`, plus an `artifactRef` member).
 * @remarks Steps: refuse absent or shortened text; parse; require an object with `summary.rowCount` a number and an `artifactRef` member; take columns (strings only), the artifact id (only when it is a GUID) and the flags.
 */
export function parseToolResultEnvelope(output: string | null, shortened: boolean): ToolResultEnvelope | null {
  if (output === null || shortened) return null;
  let value: unknown;
  try {
    value = JSON.parse(output);
  } catch {
    return null;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const root = value as Record<string, unknown>;
  const summary = root.summary;
  if (typeof summary !== 'object' || summary === null || Array.isArray(summary) || !('artifactRef' in root)) return null;
  const s = summary as Record<string, unknown>;
  if (typeof s.rowCount !== 'number') return null;
  return {
    rowCount: s.rowCount,
    truncated: root.truncated === true,
    columns: Array.isArray(s.columns) ? s.columns.filter((c): c is string => typeof c === 'string') : [],
    artifactRef: typeof root.artifactRef === 'string' && GUID.test(root.artifactRef) ? root.artifactRef.toLowerCase() : null,
    artifactUnavailable: s.artifactUnavailable === true,
  };
}

/**
 * The summary of a Run tool result.
 * @param props The parsed envelope.
 * @returns A labelled section: the record count, the truncated notice, the columns, and the download control or the reason there is none.
 */
export function ToolResultSummary({ result }: { result: ToolResultEnvelope }) {
  return (
    <section className="flex flex-col gap-1" data-testid="tool-result-summary" aria-label="Tool result">
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">Tool result</h4>
      <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5">
        <dt className="text-ink-soft">Records</dt>
        <dd className="text-ink" data-testid="tool-result-rows">
          {result.rowCount.toLocaleString()}
        </dd>
        {result.columns.length > 0 && (
          <>
            <dt className="text-ink-soft">Columns</dt>
            <dd className="font-mono text-xs text-ink">{result.columns.join(', ')}</dd>
          </>
        )}
      </dl>
      {result.truncated && (
        <p className="rounded-sm bg-warning-tint px-2 py-1 text-xs text-warning" role="status" data-testid="tool-result-truncated">
          Truncated: the tool had more records than the cap allowed, so only the first {result.rowCount.toLocaleString()} were kept.
        </p>
      )}
      {result.artifactRef ? (
        <div className="flex flex-col gap-1" data-testid="tool-result-artifact">
          <p className="text-xs text-ink-muted">The result was large, so the output holds a summary and a sample. The full result is stored as a file; it is deleted with its run or when retention ends.</p>
          <span className="flex flex-wrap items-center gap-2">
            <span className="font-mono text-xs">{result.artifactRef}</span>
            <ArtifactDownloadButton artifactId={result.artifactRef} />
          </span>
        </div>
      ) : result.artifactUnavailable ? (
        <p className="text-xs text-warning" data-testid="tool-result-unavailable">
          The full result could not be stored, so only the sample in the output is available.
        </p>
      ) : (
        <p className="text-xs text-ink-muted">Every record is in the output; there is no separate file.</p>
      )}
    </section>
  );
}
