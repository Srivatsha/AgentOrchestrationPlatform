/**
 * File: PayloadView.tsx
 * One captured text of a step or tool call (an input, an output, arguments or a result) in the shared `JsonView`, with the
 * states the Steps tab must make clear: nothing recorded, withheld because it could not be cleaned safely, and cut
 * ("Show full" fetches the full-payload route and replaces the view). Also `PayloadDialog`, which opens a full payload from an
 * issue's "Show full" action. Text is shown exactly as the Gateway returned it (already masked); nothing is un-redacted here.
 */
import { useEffect, useState } from 'react';
import { Button } from '@/shared/ui';
import { Dialog } from '@/shared/ui/Dialog';
import { JsonView } from '@/shared/ui/JsonView';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { RunPayloadDto } from '@/shared/api/IRunStepsClient';

/** Props of {@link PayloadView}. */
export interface PayloadViewProps {
  /** Heading shown above (for example "Input"). */
  label: string;
  /** The text as listed (possibly cut); null when nothing was recorded. */
  text: string | null;
  /** True when `text` was cut by the Gateway. */
  truncated: boolean;
  /** True when cleaning failed and the text is withheld. */
  withheld: boolean;
  /** Fetches the full text; called when "Show full" is pressed. */
  loadFull(signal?: AbortSignal): Promise<RunPayloadDto>;
  /** Test hook prefix. */
  testId: string;
}

/**
 * Shows one captured text.
 * @param props See {@link PayloadViewProps}.
 * @returns The labelled viewer or the matching notice.
 * @remarks
 * Steps:
 * 1. Withheld text shows a notice instead of a viewer; no text shows "None recorded".
 * 2. Otherwise show the text in `JsonView`; when it is cut, offer "Show full".
 * 3. "Show full" fetches the full payload and replaces the view; a withheld answer shows the notice; a failure shows its message and keeps the cut text.
 */
export function PayloadView({ label, text, truncated, withheld, loadFull, testId }: PayloadViewProps) {
  const [full, setFull] = useState<RunPayloadDto | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // A refresh may bring a different text for the same row: drop a fetched full text when the listed text changes.
  useEffect(() => setFull(null), [text]);

  /** Fetches the full text. */
  async function showFull(): Promise<void> {
    setBusy(true);
    setError(null);
    try {
      setFull(await loadFull());
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Could not load the full text.');
    } finally {
      setBusy(false);
    }
  }

  const isWithheld = full ? full.withheld : withheld;
  const shown = full ? full.text : text;
  return (
    <div className="flex min-w-0 flex-col gap-1" data-testid={testId}>
      <div className="flex items-center gap-2">
        <h4 className="text-xs font-medium uppercase tracking-wide text-ink-soft">{label}</h4>
        {truncated && !full && (
          <Button size="sm" variant="ghost" disabled={busy} onClick={() => void showFull()} data-testid={`${testId}-full`}>
            {busy ? 'Loading…' : 'Show full'}
          </Button>
        )}
      </div>
      {truncated && !full && (
        <p className="text-xs text-ink-soft" role="note">
          Cut to keep this list light. Show full loads all of it.
        </p>
      )}
      {error && (
        <p className="text-xs text-danger" role="alert">
          {error}
        </p>
      )}
      {isWithheld ? (
        <p className="text-xs text-ink-soft" role="note" data-testid={`${testId}-withheld`}>
          Withheld: it could not be shown safely.
        </p>
      ) : shown === null || shown === '' ? (
        <p className="text-xs text-ink-soft">None recorded.</p>
      ) : (
        <JsonView value={shown} label={label} testId={`${testId}-json`} maxHeightClass="max-h-72" />
      )}
    </div>
  );
}

/** Props of {@link PayloadDialog}. */
export interface PayloadDialogProps {
  runId: string;
  nodeId: string;
  visit: number;
  /** When set, the dialog shows this tool call's result; otherwise the step's output. */
  toolCallIndex?: number | null;
  onClose(): void;
}

/**
 * A dialog that loads and shows the full output of a step (or the full result of one of its tool calls).
 * @param props See {@link PayloadDialogProps}.
 * @returns The dialog.
 * @remarks Steps: read the matching full-payload route once on open, then show loading, the error message, the withheld notice, or the text in `JsonView`.
 */
export function PayloadDialog({ runId, nodeId, visit, toolCallIndex, onClose }: PayloadDialogProps) {
  const { runStepsClient } = useClients();
  const [state, setState] = useState<{ status: 'loading' } | { status: 'error'; message: string } | { status: 'ready'; payload: RunPayloadDto }>({ status: 'loading' });
  useEffect(() => {
    const controller = new AbortController();
    const request =
      toolCallIndex !== null && toolCallIndex !== undefined
        ? runStepsClient.getToolCallPayload(runId, nodeId, toolCallIndex, visit, 'result', controller.signal)
        : runStepsClient.getStepPayload(runId, nodeId, visit, 'output', controller.signal);
    request
      .then((payload) => {
        if (!controller.signal.aborted) setState({ status: 'ready', payload });
      })
      .catch((err: unknown) => {
        if (!controller.signal.aborted) setState({ status: 'error', message: err instanceof ApiError ? err.message : 'Could not load the full text.' });
      });
    return () => controller.abort();
  }, [runStepsClient, runId, nodeId, visit, toolCallIndex]);

  return (
    <Dialog title={`Full ${toolCallIndex !== null && toolCallIndex !== undefined ? 'tool result' : 'output'}: ${nodeId}`} onClose={onClose} widthClass="max-w-3xl">
      {state.status === 'loading' && <p className="text-sm text-ink-soft">Loading…</p>}
      {state.status === 'error' && (
        <p className="text-sm text-danger" role="alert">
          {state.message}
        </p>
      )}
      {state.status === 'ready' &&
        (state.payload.withheld ? (
          <p className="text-sm text-ink-soft">Withheld: it could not be shown safely.</p>
        ) : state.payload.text ? (
          <JsonView value={state.payload.text} label="Full payload" testId="payload-dialog-json" maxHeightClass="max-h-[60vh]" />
        ) : (
          <p className="text-sm text-ink-soft">None recorded.</p>
        ))}
    </Dialog>
  );
}
