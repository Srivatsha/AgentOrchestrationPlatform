/**
 * File: ToolResultSummary.test.tsx
 * Added 2026-11-18 (build-run-tool-step). Proves how the step details show a Run tool result: the envelope is read only
 * from complete JSON of the right shape; the summary shows the record count, the columns, a truncated notice, and for a stored
 * full result the "Download full result" control (which calls the artifact client and needs `artifacts.download`); a result
 * whose artifact could not be stored says so; the drawer shows this summary for an envelope, a plain artifact link for other
 * outputs naming an `artifactRef`, and a failed attempt's `CODE: message` with the code as its own label.
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ClientProvider } from '@/shared/api/ClientProvider';
import type { IRunStepDetailsClient } from '@/shared/api/IRunStepDetailsClient';
import { ARTIFACT_ID, fakeArtifactClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { makeStepDetails } from '@/shared/test/runFixtures';
import { StepDetailsSections } from './StepDetailsSections';
import { parseToolResultEnvelope, ToolResultSummary } from './ToolResultSummary';

/** A result envelope as the Run tool step emits it. */
function envelope(over: Record<string, unknown> = {}, summary: Record<string, unknown> = {}): string {
  return JSON.stringify({ summary: { rowCount: 900, columns: ['id', 'total'], ...summary }, sample: [{ id: 1, total: 5 }], artifactRef: ARTIFACT_ID, truncated: false, rowCount: 900, ...over });
}

describe('parseToolResultEnvelope', () => {
  it('reads count, columns, truncated flag and the artifact id', () => {
    expect(parseToolResultEnvelope(envelope({ truncated: true }), false)).toEqual({ rowCount: 900, truncated: true, columns: ['id', 'total'], artifactRef: ARTIFACT_ID, artifactUnavailable: false });
  });

  it('reads a small result with no artifact and one whose artifact could not be stored', () => {
    expect(parseToolResultEnvelope(envelope({ artifactRef: null }, { rowCount: 3, columns: undefined }), false)).toMatchObject({ rowCount: 3, artifactRef: null, columns: [] });
    expect(parseToolResultEnvelope(envelope({ artifactRef: null }, { artifactUnavailable: true }), false)).toMatchObject({ artifactUnavailable: true, artifactRef: null });
  });

  it('refuses shortened text, bad JSON, other shapes and an artifactRef that is not an id', () => {
    expect(parseToolResultEnvelope(envelope(), true)).toBeNull();
    expect(parseToolResultEnvelope(null, false)).toBeNull();
    expect(parseToolResultEnvelope('not json', false)).toBeNull();
    expect(parseToolResultEnvelope('[1]', false)).toBeNull();
    expect(parseToolResultEnvelope('{"turnText":"hi"}', false)).toBeNull();
    expect(parseToolResultEnvelope('{"summary":{"rowCount":"x"},"artifactRef":null}', false)).toBeNull();
    expect(parseToolResultEnvelope('{"summary":{"rowCount":1}}', false)).toBeNull();
    expect(parseToolResultEnvelope(envelope({ artifactRef: 'javascript:alert(1)' }), false)?.artifactRef).toBeNull();
  });
});

describe('ToolResultSummary', () => {
  it('shows the count, columns and a truncated notice, and downloads the full result', async () => {
    const artifactClient = fakeArtifactClient();
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    HTMLAnchorElement.prototype.click = vi.fn();
    const result = parseToolResultEnvelope(envelope({ truncated: true }), false)!;
    renderFramework(<ToolResultSummary result={result} />, { codes: [PERMISSIONS.artifactsDownload], clients: { artifactClient } });
    expect(screen.getByTestId('tool-result-rows')).toHaveTextContent('900');
    expect(screen.getByText('id, total')).toBeInTheDocument();
    expect(screen.getByTestId('tool-result-truncated')).toHaveTextContent('Truncated');
    fireEvent.click(screen.getByRole('button', { name: `Download artifact ${ARTIFACT_ID}` }));
    await waitFor(() => expect(artifactClient.download).toHaveBeenCalledWith(ARTIFACT_ID));
  });

  it('says download needs permission when the user lacks artifacts.download', () => {
    const result = parseToolResultEnvelope(envelope(), false)!;
    renderFramework(<ToolResultSummary result={result} />, { codes: [PERMISSIONS.agentsView] });
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.getByText(/needs permission to download artifacts/)).toBeInTheDocument();
  });

  it('says every record is in the output for a small result, and when the file could not be stored', () => {
    const small = render(<ToolResultSummary result={parseToolResultEnvelope(envelope({ artifactRef: null }, { rowCount: 3 }), false)!} />);
    expect(screen.getByText(/Every record is in the output/)).toBeInTheDocument();
    expect(screen.queryByTestId('tool-result-artifact')).not.toBeInTheDocument();
    small.unmount();
    render(<ToolResultSummary result={parseToolResultEnvelope(envelope({ artifactRef: null }, { artifactUnavailable: true }), false)!} />);
    expect(screen.getByTestId('tool-result-unavailable')).toBeInTheDocument();
  });
});

describe('step details for a Run tool step', () => {
  /** Renders the drawer sections over a step with the given output and attempts. */
  async function open(details: Parameters<typeof makeStepDetails>[0]) {
    const client: IRunStepDetailsClient = { getStepDetails: vi.fn(async () => makeStepDetails(details)) };
    render(
      <ClientProvider clients={{ runStepDetailsClient: client }}>
        <StepDetailsSections runId="r1" nodeId="fetch" visit={1} />
      </ClientProvider>,
    );
    await screen.findByTestId('drawer-step-output');
  }

  it('shows the tool result summary for an envelope, instead of the agent artifact text', async () => {
    await open({ output: envelope() });
    expect(screen.getByTestId('tool-result-summary')).toBeInTheDocument();
    expect(screen.queryByTestId('artifact-links')).not.toBeInTheDocument();
  });

  it('falls back to the artifact link for a shortened output that names an artifactRef', async () => {
    await open({ output: `{"summary":{"rowCount":900},"artifactRef":"${ARTIFACT_ID}","sample":[{"a":"xx`, outputTruncated: true });
    expect(screen.queryByTestId('tool-result-summary')).not.toBeInTheDocument();
    expect(screen.getByTestId('artifact-links')).toHaveTextContent(ARTIFACT_ID);
  });

  it('shows nothing extra for an output that is not a result', async () => {
    await open({ output: '{"turnText":"done"}' });
    expect(screen.queryByTestId('tool-result-summary')).not.toBeInTheDocument();
    expect(screen.queryByTestId('artifact-links')).not.toBeInTheDocument();
  });

  it('shows a failed attempt code as its own label', async () => {
    await open({
      output: '{"errorCode":"CONNECTION_CHANGED"}',
      attempts: [{ attempt: 1, maxAttempts: null, outcome: 'Failed', startedAt: '2026-11-18T10:00:00Z', completedAt: '2026-11-18T10:00:01Z', errorCategory: 'Validation', errorMessage: 'CONNECTION_CHANGED: the connection changed since the tool was published.' }],
    });
    expect(screen.getByTestId('drawer-attempt-error-code')).toHaveTextContent('CONNECTION_CHANGED');
    expect(screen.getByTestId('drawer-attempt-1')).toHaveTextContent('CONNECTION_CHANGED: the connection changed since the tool was published.');
  });
});
