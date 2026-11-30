/**
 * File: StepDetailsSections.tsx
 * The sections of the step details drawer that come from the step details route: the step's own input and
 * output, its attempts, and its LLM usage (model, tokens, cost). It owns the loading, error, 403 and 404 states
 * of that read. Everything shown is already redacted by the Gateway and cut at 8,000 characters; there is no
 * "show raw" control. Words, not blanks: "withheld for safety" (redaction failed), "none" (null), "shortened"
 * (cut, shown as plain text because it is no longer valid JSON), "No LLM calls" (usage recorded, none made) and
 * "Not recorded for this run" (older run) are four different statements and are never merged.
 * Updated 2026-11-11 (build-asset-secrets): "Secret withheld" chips for withheldProperties on the Input.
 * Updated 2026-11-18 (build-connector-framework): an output that names an `artifactId` shows a Download control (needs `artifacts.download`).
 * Updated 2026-11-18 (build-run-tool-step): a Run tool step's result envelope shows its record count, a truncated notice and
 * "Download full result" (ToolResultSummary); a failed Run tool attempt shows its error code (`CODE: message`) as its own label.
 * Updated 2026-11-27 (build-tabular-file-reading): a Read table step's output shows its facts, the first 50 rows and the skipped rows as plain text, or its error text and code (ReadTableSummary).
 * Updated 2026-11-30 (build-calculate-step): a Calculate step's output shows its calculated values as a name and value table (CalculateResults), results only, numbers exactly as written.
 * Updated 2026-11-19 (build-browser-engine): a browser step's screenshots show inline and its trace is an Admin-only download (BrowserEvidence).
 * Updated 2026-11-29 (build-send-email-step): a Send email step's output shows the email as sent (From, To, Subject, attached name and size, body as text, sent at, message id, login used) with a Sent badge, or a Not sent badge with the plain reason (EmailSentSummary).
 */
import { useRunStepDetails } from './hooks/useRunStepDetails';
import type { RunStepDetailsDto, StepAttemptDto, StepUsageDto } from '@/shared/api/IRunStepDetailsClient';
import { Button, CodeBlock, JsonView } from '@/shared/ui';
import { ArtifactLinks } from '@/features/agent-hub/connectors/ArtifactParts';
import { parseToolResultEnvelope, ToolResultSummary } from './ToolResultSummary';
import { BrowserEvidence, findBrowserEvidence } from './BrowserEvidence';
import { parseReadTableOutput, ReadTableSummary } from './ReadTableSummary';
import { EmailSentSummary, parseEmailOutput } from './EmailSentSummary';
import { parseQueueAddOutput, QueueAddSummary } from './QueueAddSummary';
import { CalculateResults, parseCalculateResults } from './CalculateResults';

/** Gateway cut length, named in the shortened notice. */
const CUT_CHARS = '8,000';

/** A labelled group, matching the drawer's other sections. */
function Group({ title, children, testId }: { title: string; children: React.ReactNode; testId: string }) {
  return (
    <section className="flex flex-col gap-1" data-testid={testId}>
      <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">{title}</h4>
      {children}
    </section>
  );
}

/** "13 Nov 2026, 10:04:12" style text for an ISO instant, or an em dash. */
function when(iso: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

/** Dollar amount with enough places for small LLM costs. */
function money(usd: number): string {
  return `$${usd.toFixed(4)}`;
}

/** Props of {@link Payload}. */
interface PayloadProps {
  title: string;
  testId: string;
  text: string | null;
  truncated: boolean;
  withheld: boolean;
  /** Names of input properties whose secret value is withheld (input only). */
  withheldProperties?: readonly string[];
}

/**
 * One payload (input or output).
 * @param props Title, test id, the redacted text, and the truncated and withheld flags.
 * @returns Withheld notice, "none", shortened plain text with a notice, or formatted JSON.
 * @remarks
 * Steps:
 * 1. Withheld wins: say it was withheld for safety, never "none".
 * 2. Null text means the step had none.
 * 3. Truncated text is no longer valid JSON, so show it as plain text with a "shortened" notice.
 * 4. Otherwise show it with the shared JSON viewer.
 */
function Payload({ title, testId, text, truncated, withheld, withheldProperties = [] }: PayloadProps) {
  return (
    <Group title={title} testId={testId}>
      {withheldProperties.length > 0 && (
        <p className="flex flex-wrap items-center gap-1.5 text-xs text-ink-soft" data-testid={`${testId}-secret-withheld`}>
          {withheldProperties.map((name) => (
            <span key={name} className="inline-flex items-center gap-1 rounded-sm bg-surface-2 px-1.5 py-0.5 font-medium text-ink">
              <span className="font-mono">{name}</span>
              <span>Secret withheld</span>
            </span>
          ))}
          <span className="text-ink-muted">Secret asset values are never shown here.</span>
        </p>
      )}
      {withheld ? (
        <p className="text-warning" data-testid={`${testId}-withheld`}>
          Withheld for safety. The platform could not redact this value, so it is not shown.
        </p>
      ) : text === null ? (
        <p className="text-ink-soft" data-testid={`${testId}-none`}>
          None. The step recorded no {title.toLowerCase()}.
        </p>
      ) : truncated ? (
        <>
          <p className="text-xs text-ink-muted" data-testid={`${testId}-shortened`}>
            Shortened: only the first {CUT_CHARS} characters are shown, so this is plain text rather than formatted JSON.
          </p>
          <CodeBlock code={text} language="text" label={`${title} (shortened)`} testId={`${testId}-text`} defaultWrap maxHeightClass="max-h-48" />
        </>
      ) : (
        <JsonView value={text} label={title} testId={`${testId}-json`} maxHeightClass="max-h-48" />
      )}
    </Group>
  );
}

/**
 * Reads the stable error code a Run tool failure puts first in its message.
 * @param message The attempt's error message, or null.
 * @returns The code of a message shaped `CODE: text` (capitals, digits and underscores, at least two parts), else null.
 */
function errorCodeOf(message: string | null | undefined): string | null {
  const m = message ? /^([A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+):/.exec(message) : null;
  return m ? m[1] : null;
}

/**
 * The attempts list.
 * @param props The attempts.
 * @returns One line per attempt: "Attempt 2 of 3" (or "Attempt 2" when the maximum is unknown), outcome, timing, error.
 */
function Attempts({ attempts }: { attempts: readonly StepAttemptDto[] }) {
  return (
    <Group title="Attempts" testId="drawer-attempts">
      <ol className="flex flex-col gap-1.5">
        {attempts.map((a) => (
          <li key={a.attempt} className="rounded-md border border-line px-3 py-1.5" data-testid={`drawer-attempt-${a.attempt}`}>
            <p className="flex flex-wrap items-baseline gap-x-2">
              <span className="font-medium text-ink">{a.maxAttempts ? `Attempt ${a.attempt} of ${a.maxAttempts}` : `Attempt ${a.attempt}`}</span>
              <span className="text-ink-soft">{a.outcome}</span>
            </p>
            <p className="text-xs text-ink-muted">
              {when(a.startedAt)}
              {a.completedAt ? ` to ${when(a.completedAt)}` : ' (not finished)'}
            </p>
            {(a.errorCategory || a.errorMessage) && (
              <p className="mt-1 text-ink">
                {a.errorCategory && <span className="font-medium">{a.errorCategory}. </span>}
                {errorCodeOf(a.errorMessage) ? (
                  <>
                    <span className="font-mono text-xs font-medium" data-testid="drawer-attempt-error-code">
                      {errorCodeOf(a.errorMessage)}
                    </span>
                    {a.errorMessage!.slice(errorCodeOf(a.errorMessage)!.length)}
                  </>
                ) : (
                  a.errorMessage
                )}
              </p>
            )}
          </li>
        ))}
      </ol>
    </Group>
  );
}

/**
 * The LLM usage block.
 * @param props Whether usage was recorded, and the usage when there is some.
 * @returns "Not recorded for this run", "No LLM calls", or totals with one row per call.
 */
function Usage({ recorded, usage }: { recorded: boolean; usage: StepUsageDto | null }) {
  return (
    <Group title="Model, tokens and cost" testId="drawer-usage">
      {!recorded ? (
        <p className="text-ink-soft" data-testid="drawer-usage-not-recorded">
          Not recorded for this run.
        </p>
      ) : !usage ? (
        <p className="text-ink-soft" data-testid="drawer-usage-none">
          No LLM calls.
        </p>
      ) : (
        <>
          <dl className="grid grid-cols-[auto,1fr] gap-x-4 gap-y-0.5" data-testid="drawer-usage-totals">
            <dt className="text-ink-soft">Calls</dt>
            <dd className="text-ink">{usage.callCount}</dd>
            <dt className="text-ink-soft">Prompt tokens</dt>
            <dd className="text-ink">{usage.totalPromptTokens.toLocaleString()}</dd>
            <dt className="text-ink-soft">Completion tokens</dt>
            <dd className="text-ink">{usage.totalCompletionTokens.toLocaleString()}</dd>
            <dt className="text-ink-soft">Cost</dt>
            <dd className="text-ink">{money(usage.totalCostUsd)}</dd>
          </dl>
          {usage.callCount > usage.calls.length && (
            <p className="text-xs text-ink-muted" data-testid="drawer-usage-partial">
              Showing first {usage.calls.length} of {usage.callCount} calls. The totals cover all of them.
            </p>
          )}
          <ul className="flex flex-col gap-1">
            {usage.calls.map((c, i) => (
              <li key={i} className="rounded-md border border-line px-3 py-1" data-testid="drawer-usage-call">
                <p className="text-ink">
                  <span className="font-mono text-xs">{c.model}</span> <span className="text-ink-soft">({c.provider})</span>
                </p>
                <p className="text-xs text-ink-muted">
                  {c.promptTokens.toLocaleString()} prompt, {c.completionTokens.toLocaleString()} completion, {money(c.costUsd)}
                </p>
              </li>
            ))}
          </ul>
        </>
      )}
    </Group>
  );
}

/** Props of {@link StepDetailsSections}. */
export interface StepDetailsSectionsProps {
  runId: string;
  /** The step's node. */
  nodeId: string;
  /** The step's visit from the timeline. */
  visit: number;
}

/**
 * The step-details-route sections of the drawer.
 * @param props Run, node and visit of the opened step.
 * @returns Loading text, an error panel, or the input, output, attempts and usage sections.
 * @remarks
 * Steps:
 * 1. Read the step (see `useRunStepDetails`: once on open, refreshed only while the step is live).
 * 2. Loading: say so. Error: 403 says no permission, 404 says the details are not available, anything else shows the message with Try again.
 * 3. Ready: show input, output, attempts and usage.
 */
export function StepDetailsSections({ runId, nodeId, visit }: StepDetailsSectionsProps) {
  const result = useRunStepDetails(runId, nodeId, visit);
  if (result.status === 'idle') return null;
  if (result.status === 'loading') {
    return (
      <p className="text-ink-soft" role="status" data-testid="drawer-details-loading">
        Loading the step&apos;s input, output, attempts and usage…
      </p>
    );
  }
  if (result.status === 'error') {
    const status = result.error.status;
    return (
      <section className="flex flex-col gap-2 rounded-md border border-danger bg-danger-tint px-3 py-2 text-ink" role="alert" data-testid="drawer-details-error">
        {status === 403 ? (
          <p>You do not have permission to view this step&apos;s input, output, attempts and usage.</p>
        ) : status === 404 ? (
          <p>The details of this step are not available. It may no longer exist, or it is not one you can read.</p>
        ) : (
          <>
            <p>The step&apos;s details could not be loaded. {result.error.message}</p>
            <div>
              <Button size="sm" onClick={result.retry} data-testid="drawer-details-retry">
                Try again
              </Button>
            </div>
          </>
        )}
      </section>
    );
  }
  const d: RunStepDetailsDto = result.details;
  const envelope = d.outputWithheld ? null : parseToolResultEnvelope(d.output, d.outputTruncated);
  const readTable = d.outputWithheld ? null : parseReadTableOutput(d.output, d.outputTruncated);
  const email = d.outputWithheld ? null : parseEmailOutput(d.output, d.outputTruncated);
  const queueAdd = d.outputWithheld ? null : parseQueueAddOutput(d.output, d.outputTruncated);
  const calculated = d.outputWithheld ? null : parseCalculateResults(d.nodeType, d.output, d.outputTruncated);
  const evidence = findBrowserEvidence(d.outputWithheld ? null : d.output, d.outputTruncated, d.attempts.map((a) => a.errorMessage));
  return (
    <>
      <Payload title="Input" testId="drawer-step-input" text={d.input} truncated={d.inputTruncated} withheld={d.inputWithheld} withheldProperties={d.withheldProperties ?? []} />
      {email && <EmailSentSummary result={email} />}
      {calculated && <CalculateResults rows={calculated} />}
      <Payload title="Output" testId="drawer-step-output" text={d.output} truncated={d.outputTruncated} withheld={d.outputWithheld} />
      {!d.outputWithheld && (envelope ? <ToolResultSummary result={envelope} /> : <ArtifactLinks text={d.output} />)}
      {readTable && <ReadTableSummary result={readTable} errorMessages={d.attempts.map((a) => a.errorMessage)} />}
      {queueAdd && <QueueAddSummary result={queueAdd} />}
      <BrowserEvidence evidence={evidence} />
      <Attempts attempts={d.attempts} />
      <Usage recorded={d.usageRecorded} usage={d.usage} />
    </>
  );
}
