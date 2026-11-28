/**
 * File: QueueItemDetail.tsx
 * Added 2026-11-28 (build-queue-dispatch; mockup tabs 4 and 5). The detail of one work queue item under its row in Runs > Work queues: what the platform recorded (added by, waited,
 * handled, attempts, outcome and whether a person was needed, the failure's category, reason and message, the last step), the input metadata and its reporting fields, the attempts
 * table (#, run link, started, took, outcome, reason) and the output (result and reporting fields, with "Copy JSON") with the result-state messages. It loads
 * `GET /api/v1/queues/{queueId}/items/{itemId}` (`{ item, attempts, content }`; the Content card comes before Input metadata and draws the email view for an email item). Every value is workflow, file or email data and is drawn as PLAIN TEXT only (React text, no HTML, no auto-links);
 * run ids are links built from a validated id, never from item text. An email item shows its email view from the content, or a note pointing to the run page when the content is missing.
 */
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useProjectScope } from '@/features/projects/useProjectScope';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { QueueAttempt, QueueItemDetail as QueueItemDetailDto } from '@/shared/api/IQueueClient';
import { Button } from '@/shared/ui';
import { CategoryBadge } from './QueueResultCell';
import { ItemErrorText } from './ItemErrorText';
import { QueueItemEmailView, parseEmailPayload } from './QueueItemEmailView';
import { attemptOutcomeLabel, durationText, resultState, RESULT_STATE_MESSAGES, secondsBetween, shortRunLabel, sourceBadge, valueText } from './queueItemView';

/** The shape of a GUID, the only run id a link is built from. */
const GUID = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;

/** Formats a timestamp for a table cell. */
function when(value: string | null | undefined): string {
  return value ? new Date(value).toLocaleString() : '—';
}

/**
 * A link to a run (kept in the project scope), or plain text when the id is not a GUID.
 * @param runId The run id.
 * @param scopeProjectId The selected project, kept in the URL.
 */
function RunLink({ runId, scopeProjectId }: { runId: string; scopeProjectId: string | null }) {
  if (!GUID.test(runId)) return <span className="font-mono">{runId}</span>;
  return (
    <Link to={`/runs/${encodeURIComponent(runId)}${scopeProjectId ? `?projectId=${encodeURIComponent(scopeProjectId)}` : ''}`} className="font-mono text-accent hover:underline">
      {shortRunLabel(runId)}
    </Link>
  );
}

/** A key and value list of plain text, one pair per entry. */
function Pairs({ values, testId }: { values: Record<string, unknown>; testId: string }) {
  const keys = Object.keys(values);
  if (keys.length === 0) return <p className="text-ink-muted">None.</p>;
  return (
    <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-0.5" data-testid={testId}>
      {keys.map((k) => (
        <div key={k} className="contents">
          <dt className="font-mono text-ink-soft">{k}</dt>
          <dd className="min-w-0 break-words font-mono">{typeof values[k] === 'string' ? (values[k] as string) : valueText(values[k])}</dd>
        </div>
      ))}
    </dl>
  );
}

/**
 * Formats one content value as plain text.
 * @param value The parsed JSON value.
 * @returns A string as itself; a nested object or list as indented JSON text; null as "null"; other values as text.
 */
function contentValueText(value: unknown): string {
  if (typeof value === 'string') return value;
  if (value !== null && typeof value === 'object') return JSON.stringify(value, null, 2);
  return value === null || value === undefined ? 'null' : String(value);
}

/**
 * The item content as a key and value list (plain text; nested values as formatted JSON text).
 * @param content The parsed content.
 * @remarks Steps: an object is one row per key; any other JSON value is shown as one formatted text block.
 */
function ContentList({ content }: { content: unknown }) {
  if (content !== null && typeof content === 'object' && !Array.isArray(content)) {
    const values = content as Record<string, unknown>;
    const keys = Object.keys(values);
    if (keys.length === 0) return <p className="text-ink-muted">The content is empty.</p>;
    return (
      <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-0.5" data-testid="item-content">
        {keys.map((k) => (
          <div key={k} className="contents">
            <dt className="font-mono text-ink-soft">{k}</dt>
            <dd className="min-w-0 whitespace-pre-wrap break-words font-mono">{contentValueText(values[k])}</dd>
          </div>
        ))}
      </dl>
    );
  }
  return <pre className="whitespace-pre-wrap break-words font-mono" data-testid="item-content">{contentValueText(content)}</pre>;
}

/** One labelled fact of the recorded-by-the-platform list. */
function Fact({ label, children, testId }: { label: string; children: React.ReactNode; testId?: string }) {
  return (
    <>
      <dt className="text-ink-soft">{label}</dt>
      <dd className="min-w-0 break-words" data-testid={testId}>{children}</dd>
    </>
  );
}

/**
 * The attempts table.
 * @param attempts The attempts, in order.
 * @param scopeProjectId The project scope for run links.
 */
function AttemptsTable({ attempts, scopeProjectId }: { attempts: QueueAttempt[]; scopeProjectId: string | null }) {
  if (attempts.length === 0) return <p className="text-ink-muted">No attempts yet: no run has picked the item up.</p>;
  return (
    <div className="overflow-x-auto rounded-sm border border-line">
      <table className="w-full border-collapse text-left text-xs" data-testid="item-attempts">
        <thead className="bg-surface-2">
          <tr>
            {['#', 'Run', 'Started', 'Took', 'Outcome', 'Reason'].map((h) => (
              <th key={h} scope="col" className="px-2 py-1 font-medium text-ink-soft">
                {h}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {attempts.map((a) => (
            <tr key={a.n} className="border-t border-line align-top">
              <td className="px-2 py-1">{a.n}</td>
              <td className="px-2 py-1">{a.runId ? <RunLink runId={a.runId} scopeProjectId={scopeProjectId} /> : '—'}</td>
              <td className="px-2 py-1">{when(a.claimedAt)}</td>
              <td className="px-2 py-1">{durationText(secondsBetween(a.claimedAt, a.endedAt))}</td>
              <td className="px-2 py-1">
                <span className="mr-1">{attemptOutcomeLabel(a.outcome, a.category)}</span>
                <CategoryBadge category={a.category} />
              </td>
              <td className="px-2 py-1 font-mono">{a.reasonCode ?? '—'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

/**
 * The detail of one item, loaded when shown.
 * @param queueId The queue.
 * @param itemId The item.
 * @remarks
 * Steps:
 * 1. Load the item and its attempts; 404 and other failures show a plain message, and 403 says so.
 * 2. Show what the platform recorded: added (source badge, run, step, batch, row), waited, handled, attempts, outcome and whether a person was needed, failure, last step.
 * 3. Show the input metadata fields, the attempts table, and the output: result and reporting fields as plain text, or the result-state message; a failed item shows its last error.
 * 4. "Copy JSON" copies the stored output (result and fields) as indented text and says "Copied".
 */
export function QueueItemDetail({ queueId, itemId }: { queueId: string; itemId: string }) {
  const { queueClient } = useClients();
  const { projectId: scopeProjectId } = useProjectScope();
  const [state, setState] = useState<{ status: 'loading' } | { status: 'ready'; detail: QueueItemDetailDto } | { status: 'error'; message: string }>({ status: 'loading' });
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    let cancelled = false;
    setState({ status: 'loading' });
    queueClient
      .getItem(queueId, itemId)
      .then((detail) => {
        if (!cancelled) setState({ status: 'ready', detail });
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        const message = e instanceof ApiError ? (e.status === 403 ? 'You do not have permission to view this item.' : e.status === 404 ? 'This item no longer exists, or it is not one you can read.' : e.message) : 'The item could not be loaded.';
        setState({ status: 'error', message });
      });
    return () => {
      cancelled = true;
    };
  }, [queueClient, queueId, itemId]);

  if (state.status === 'loading') return <p className="py-2 text-xs text-ink-soft">Loading item…</p>;
  if (state.status === 'error') {
    return (
      <p className="py-2 text-xs text-danger" role="alert">
        {state.message}
      </p>
    );
  }

  const { item, attempts, content } = state.detail;
  const hasContent = content !== null && content !== undefined;
  const emailContent = hasContent ? parseEmailPayload(content) : null;
  const meta = item.inputMetadata ?? null;
  const summary = item.attemptsSummary ?? attempts?.summary ?? null;
  const list = attempts?.attempts ?? [];
  const last = list.at(-1);
  const output = item.output ?? null;
  const result = output?.result ?? item.result ?? null;
  const fields = output?.fields ?? null;
  const st = resultState(item);
  const source = meta?.source ?? item.addedBy?.source ?? null;
  const addedRun = meta?.runId ?? item.addedBy?.runId ?? item.addedByRunId ?? null;
  const badge = sourceBadge(source);
  const copyable = output ? { ...(result ? { result } : {}), ...(fields ? { fields } : {}) } : null;

  /** Copies the output JSON to the clipboard and shows "Copied". */
  async function copyJson() {
    try {
      await navigator.clipboard.writeText(JSON.stringify(copyable ?? {}, null, 2));
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }

  return (
    <div className="flex flex-col gap-3 text-xs" data-testid="item-detail">
      <h3 className="text-sm font-semibold text-ink">Item {item.reference || item.itemId}</h3>

      <section className="flex flex-col gap-1" aria-label="Recorded by the platform">
        <h4 className="font-medium uppercase tracking-wide text-ink-soft">Recorded by the platform</h4>
        <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-1">
          <Fact label="Added" testId="item-added">
            {badge && <span className="mr-2 rounded-full bg-surface-2 px-2 py-0.5 text-ink-muted">{badge}</span>}
            {addedRun && <RunLink runId={addedRun} scopeProjectId={scopeProjectId} />}
            {meta?.step && <span> · step “{meta.step}”</span>}
            {(meta?.batch ?? item.batchId) && <span> · batch “{meta?.batch ?? item.batchId}”</span>}
            {meta?.row !== undefined && <span> · row {meta.row}</span>}
            {!badge && !addedRun && '—'}
          </Fact>
          <Fact label="Waited" testId="item-waited">{summary?.waitSeconds !== undefined ? `${durationText(summary.waitSeconds)} before it was picked up` : '—'}</Fact>
          <Fact label="Handled" testId="item-handled">{summary?.handlingSeconds !== undefined ? durationText(summary.handlingSeconds) : '—'}</Fact>
          <Fact label="Attempts" testId="item-attempt-count">{summary?.attempts ?? list.length}</Fact>
          <Fact label="Outcome" testId="item-outcome">
            {output?.outcome ?? item.statusName}
            {summary?.neededPerson !== undefined && <span> · needed a person: {summary.neededPerson ? 'yes' : 'no'}</span>}
          </Fact>
          {st.kind === 'failed' && (
            <Fact label="Failure" testId="item-failure-detail">
              <CategoryBadge category={st.category} /> {st.reasonCode && <span className="font-mono">{st.reasonCode}</span>}
              <div>
                <ItemErrorText text={st.message} />
              </div>
            </Fact>
          )}
          <Fact label="Last step" testId="item-last-step">{last?.lastStep ? `“${last.lastStep}”` : '—'}</Fact>
          {item.lastRunId && (
            <Fact label="Run" testId="item-last-run">
              <RunLink runId={item.lastRunId} scopeProjectId={scopeProjectId} /> · {summary?.attempts ?? item.runAttempts ?? 0} {(summary?.attempts ?? item.runAttempts ?? 0) === 1 ? 'attempt' : 'attempts'}
            </Fact>
          )}
        </dl>
        {source === 'email' && !emailContent && <p className="text-ink-muted" data-testid="item-email-note">This item came from an email. Its email view is on the page of the run that handled it.</p>}
      </section>

      <section className="flex flex-col gap-1" aria-label="Content">
        <h4 className="font-medium uppercase tracking-wide text-ink-soft">Content</h4>
        {emailContent ? (
          <QueueItemEmailView payload={content} />
        ) : hasContent ? (
          <ContentList content={content} />
        ) : (
          <p className="text-ink-muted" data-testid="item-content-none">This item has no stored content.</p>
        )}
        <p className="text-ink-muted">What the performer workflow receives as its input. Shown as plain text; it may include email text, so treat it as untrusted.</p>
      </section>

      <section className="flex flex-col gap-1" aria-label="Input metadata">
        <h4 className="font-medium uppercase tracking-wide text-ink-soft">Input metadata</h4>
        {meta ? (
          <>
            <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-0.5" data-testid="item-input-meta">
              {meta.source && <Fact label="Source">{meta.source}</Fact>}
              {meta.workflowVersionId && <Fact label="Version"><span className="font-mono">{meta.workflowVersionId}</span></Fact>}
              {meta.addedAt && <Fact label="Added at">{when(meta.addedAt)}</Fact>}
            </dl>
            <h5 className="mt-1 text-ink-soft">Fields</h5>
            <Pairs values={meta.fields ?? {}} testId="item-input-fields" />
          </>
        ) : (
          <p className="text-ink-muted">No input metadata was recorded for this item.</p>
        )}
      </section>

      <section className="flex flex-col gap-1" aria-label="Attempts">
        <h4 className="font-medium uppercase tracking-wide text-ink-soft">Attempts</h4>
        <AttemptsTable attempts={list} scopeProjectId={scopeProjectId} />
      </section>

      <section className="flex flex-col gap-1" aria-label="Output">
        <h4 className="font-medium uppercase tracking-wide text-ink-soft">Output</h4>
        {st.kind === 'failed' && !result && <p className="text-ink-muted">Failed items show the last error instead of a result.</p>}
        {result ? (
          <>
            <h5 className="text-ink-soft">Result</h5>
            <Pairs values={result} testId="item-output-result" />
          </>
        ) : (
          (st.kind === 'none' || st.kind === 'too-large' || st.kind === 'invalid') && <p className="text-ink-muted" data-testid="item-result-state">{RESULT_STATE_MESSAGES[st.kind]}</p>
        )}
        {output?.fieldsError && <p className="text-ink-muted">The reporting fields could not be stored ({output.fieldsError}).</p>}
        {fields && Object.keys(fields).length > 0 && (
          <>
            <h5 className="text-ink-soft">Reporting fields</h5>
            <Pairs values={fields} testId="item-output-fields" />
          </>
        )}
        <div className="flex items-center gap-2">
          <Button size="sm" disabled={!copyable || Object.keys(copyable).length === 0} onClick={() => void copyJson()}>
            Copy JSON
          </Button>
          {copied && <span role="status" className="text-ink-muted">Copied</span>}
        </div>
        <p className="text-ink-muted">All values are shown as plain text. Saved from the End step on success and on failure, up to 16 KB, secrets masked.</p>
      </section>
    </div>
  );
}
