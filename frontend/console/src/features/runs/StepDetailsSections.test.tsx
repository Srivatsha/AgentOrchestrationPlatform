/**
 * File: StepDetailsSections.test.tsx
 * Tests the step details part of the run step drawer with a faked `IRunStepDetailsClient` (never the network):
 * it reads when a step is opened and again only while that step is live, shows input, output, attempts and usage,
 * says "shortened", "withheld", "none", "No LLM calls" and "Not recorded for this run" as different things, and
 * handles loading, error, 403 and 404. Fake timers drive the live refresh.
 * Updated 2026-11-11 (build-asset-secrets): secret Text asset tests.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { IRunStepDetailsClient, RunStepDetailsDto } from '@/shared/api/IRunStepDetailsClient';
import { makeStepDetails } from '@/shared/test/runFixtures';
import { STEP_DETAILS_REFRESH_MS } from './hooks/useRunStepDetails';
import { StepDetailsSections } from './StepDetailsSections';

/** A client replying with each queued reply in turn (the last repeats); an ApiError reply is thrown. */
function clientReturning(replies: Array<RunStepDetailsDto | ApiError>) {
  let i = 0;
  return {
    getStepDetails: vi.fn(async () => {
      const reply = replies[Math.min(i++, replies.length - 1)];
      if (reply instanceof ApiError) throw reply;
      return reply;
    }),
  } satisfies IRunStepDetailsClient;
}

/** Renders the sections for one step under a provider carrying the fake client. */
function show(client: IRunStepDetailsClient, nodeId = 'check', visit = 1) {
  return render(
    <ClientProvider clients={{ runStepDetailsClient: client }}>
      <StepDetailsSections runId="r1" nodeId={nodeId} visit={visit} />
    </ClientProvider>,
  );
}

/** Lets pending promises settle. */
async function settle(): Promise<void> {
  await act(async () => {
    await Promise.resolve();
  });
}

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

describe('StepDetailsSections', () => {
  it('reads once on open with the node and visit, and shows loading first', async () => {
    const client = clientReturning([makeStepDetails()]);
    show(client, 'check', 2);
    expect(screen.getByTestId('drawer-details-loading')).toBeInTheDocument();
    await settle();
    expect(client.getStepDetails).toHaveBeenCalledTimes(1);
    expect(client.getStepDetails).toHaveBeenCalledWith('r1', 'check', 2, expect.anything());
    expect(screen.queryByTestId('drawer-details-loading')).toBeNull();
  });

  it('shows formatted input and output', async () => {
    show(clientReturning([makeStepDetails({ input: '{"claimId":"c-1"}', output: '{"ok":true}' })]));
    await settle();
    expect(screen.getByTestId('drawer-step-input-json')).toHaveTextContent('claimId');
    expect(screen.getByTestId('drawer-step-output-json')).toHaveTextContent('ok');
  });

  it('shows a cut payload as plain text with a shortened notice, not as invalid JSON', async () => {
    show(clientReturning([makeStepDetails({ input: '{"a":"xxxx', inputTruncated: true })]));
    await settle();
    expect(screen.getByTestId('drawer-step-input-shortened')).toHaveTextContent('Shortened');
    expect(screen.getByTestId('drawer-step-input-text')).toHaveTextContent('{"a":"xxxx');
    expect(screen.queryByTestId('drawer-step-input-json-invalid')).toBeNull();
    expect(screen.queryByText(/Not valid JSON/)).toBeNull();
  });

  it('says withheld for safety when redaction failed, and none when a payload is null', async () => {
    show(clientReturning([makeStepDetails({ input: null, inputWithheld: true, output: null })]));
    await settle();
    expect(screen.getByTestId('drawer-step-input-withheld')).toHaveTextContent('Withheld for safety');
    expect(screen.queryByTestId('drawer-step-input-none')).toBeNull();
    expect(screen.getByTestId('drawer-step-output-none')).toHaveTextContent('None');
  });

  it('writes attempts with and without a known maximum, and their errors', async () => {
    show(
      clientReturning([
        makeStepDetails({
          attempts: [
            { attempt: 1, maxAttempts: 3, startedAt: '2026-01-01T00:00:01Z', completedAt: '2026-01-01T00:00:02Z', outcome: 'Failed', errorCategory: 'Transient', errorMessage: 'HTTP 503' },
            { attempt: 2, maxAttempts: 3, startedAt: '2026-01-01T00:00:03Z', completedAt: null, outcome: 'Running', errorCategory: null, errorMessage: null },
          ],
        }),
      ]),
    );
    await settle();
    expect(screen.getByTestId('drawer-attempt-1')).toHaveTextContent('Attempt 1 of 3');
    expect(screen.getByTestId('drawer-attempt-1')).toHaveTextContent('HTTP 503');
    expect(screen.getByTestId('drawer-attempt-2')).toHaveTextContent('not finished');
  });

  it('writes "Attempt 2" without "of N" when the maximum is unknown', async () => {
    show(clientReturning([makeStepDetails({ attempts: [{ attempt: 2, maxAttempts: null, startedAt: '2026-01-01T00:00:01Z', completedAt: null, outcome: 'Succeeded', errorCategory: null, errorMessage: null }] })]));
    await settle();
    expect(screen.getByTestId('drawer-attempt-2')).toHaveTextContent(/^Attempt 2(?! of)/);
    expect(screen.getByTestId('drawer-attempt-2')).not.toHaveTextContent('of');
  });

  it('shows model, tokens, cost and per-call rows, and says when only the first calls are listed', async () => {
    const call = { provider: 'openai', model: 'gpt-4o', promptTokens: 1200, completionTokens: 300, costUsd: 0.0123, recordedAt: '2026-01-01T00:00:02Z' };
    show(clientReturning([makeStepDetails({ usage: { calls: [call, call], callCount: 5, totalPromptTokens: 3000, totalCompletionTokens: 750, totalCostUsd: 0.0456 } })]));
    await settle();
    expect(screen.getByTestId('drawer-usage-totals')).toHaveTextContent('$0.0456');
    expect(screen.getByTestId('drawer-usage-totals')).toHaveTextContent('3,000');
    expect(screen.getAllByTestId('drawer-usage-call')).toHaveLength(2);
    expect(screen.getAllByTestId('drawer-usage-call')[0]).toHaveTextContent('gpt-4o');
    expect(screen.getByTestId('drawer-usage-partial')).toHaveTextContent('Showing first 2 of 5 calls');
  });

  it('tells "No LLM calls" apart from "Not recorded for this run"', async () => {
    const none = show(clientReturning([makeStepDetails({ usageRecorded: true, usage: null })]));
    await settle();
    expect(screen.getByTestId('drawer-usage-none')).toHaveTextContent('No LLM calls');
    expect(screen.queryByTestId('drawer-usage-not-recorded')).toBeNull();
    none.unmount();
    show(clientReturning([makeStepDetails({ usageRecorded: false, usage: null })]));
    await settle();
    expect(screen.getByTestId('drawer-usage-not-recorded')).toHaveTextContent('Not recorded for this run');
    expect(screen.queryByTestId('drawer-usage-none')).toBeNull();
  });

  it('does not read again for a finished step', async () => {
    const client = clientReturning([makeStepDetails({ state: 'Succeeded' })]);
    show(client);
    await settle();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS * 4);
    });
    expect(client.getStepDetails).toHaveBeenCalledTimes(1);
  });

  it('re-reads a live step on the interval and stops when it finishes', async () => {
    const client = clientReturning([makeStepDetails({ state: 'Running', output: null }), makeStepDetails({ state: 'Succeeded', output: '{"done":1}' })]);
    show(client);
    await settle();
    expect(screen.getByTestId('drawer-step-output-none')).toBeInTheDocument();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS);
    });
    expect(client.getStepDetails).toHaveBeenCalledTimes(2);
    expect(screen.getByTestId('drawer-step-output-json')).toHaveTextContent('done');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS * 4);
    });
    expect(client.getStepDetails).toHaveBeenCalledTimes(2);
  });

  it('stops reading when the drawer closes', async () => {
    const client = clientReturning([makeStepDetails({ state: 'WaitingOnApproval' })]);
    const view = show(client);
    await settle();
    view.unmount();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS * 3);
    });
    expect(client.getStepDetails).toHaveBeenCalledTimes(1);
  });

  it('keeps the last answer when a refresh fails', async () => {
    const client = clientReturning([makeStepDetails({ state: 'Running' }), new ApiError('boom', 500, 'unknown'), makeStepDetails({ state: 'Succeeded' })]);
    show(client);
    await settle();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS);
    });
    expect(screen.queryByTestId('drawer-details-error')).toBeNull();
    expect(screen.getByTestId('drawer-step-input')).toBeInTheDocument();
  });

  it('says there is no permission on a 403 and does not offer to retry', async () => {
    show(clientReturning([new ApiError('Forbidden', 403, 'forbidden')]));
    await settle();
    expect(screen.getByTestId('drawer-details-error')).toHaveTextContent('do not have permission');
    expect(screen.queryByTestId('drawer-details-retry')).toBeNull();
  });

  it('says the details are not available on a 404', async () => {
    show(clientReturning([new ApiError('Not found', 404, 'not-found')]));
    await settle();
    expect(screen.getByTestId('drawer-details-error')).toHaveTextContent('not available');
  });

  it('shows another failure with its message and a Try again that reads again', async () => {
    const client = clientReturning([new ApiError('Server error', 500, 'unknown'), makeStepDetails()]);
    show(client);
    await settle();
    expect(screen.getByTestId('drawer-details-error')).toHaveTextContent('Server error');
    fireEvent.click(screen.getByTestId('drawer-details-retry'));
    await settle();
    expect(client.getStepDetails).toHaveBeenCalledTimes(2);
    expect(screen.getByTestId('drawer-step-input')).toBeInTheDocument();
  });

  it('reads again when another step is opened, not before', async () => {
    const client = clientReturning([makeStepDetails()]);
    const view = show(client, 'check');
    await settle();
    view.rerender(
      <ClientProvider clients={{ runStepDetailsClient: client }}>
        <StepDetailsSections runId="r1" nodeId="fix" visit={1} />
      </ClientProvider>,
    );
    await settle();
    expect(client.getStepDetails).toHaveBeenCalledTimes(2);
    expect(client.getStepDetails).toHaveBeenLastCalledWith('r1', 'fix', 1, expect.anything());
  });

  it('pauses the live refresh while the tab is hidden and reads once when it is visible again', async () => {
    const client = clientReturning([makeStepDetails({ state: 'Running' })]);
    const setHidden = (hidden: boolean) => {
      Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
      document.dispatchEvent(new Event('visibilitychange'));
    };
    try {
      show(client);
      await settle();
      setHidden(true);
      await vi.advanceTimersByTimeAsync(STEP_DETAILS_REFRESH_MS * 4);
      expect(client.getStepDetails).toHaveBeenCalledTimes(1);
      setHidden(false);
      await settle();
      expect(client.getStepDetails).toHaveBeenCalledTimes(2);
    } finally {
      setHidden(false);
    }
  });
});

describe('StepDetailsSections withheld secret properties (build-asset-secrets)', () => {
  it('shows each withheld property as a "Secret withheld" chip, as text, with the marker in the input', async () => {
    show(clientReturning([makeStepDetails({ input: '{"token2":"[secret withheld]","claimId":"c-1"}', withheldProperties: ['token2'] })]));
    await settle();
    const chips = screen.getByTestId('drawer-step-input-secret-withheld');
    expect(chips).toHaveTextContent('token2');
    expect(chips).toHaveTextContent('Secret withheld');
    expect(screen.queryByRole('button', { name: /reveal|show secret|copy value/i })).not.toBeInTheDocument();
  });

  it('shows no secret notice when withheldProperties is empty or missing', async () => {
    show(clientReturning([makeStepDetails({ withheldProperties: [] })]));
    await settle();
    expect(screen.queryByTestId('drawer-step-input-secret-withheld')).not.toBeInTheDocument();
  });
});
