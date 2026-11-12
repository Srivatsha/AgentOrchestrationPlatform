/**
 * File: TestRunDialog.test.tsx
 * Component tests for Studio's Test run dialog: invalid JSON blocks the run, the unsaved-edits branch
 * warns and offers Promote... / run anyway, the nothing-promoted branch offers the release page, the
 * last input is remembered per workflow, and plain Enter runs with it.
 */
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { TestRunDialog, type TestRunDialogProps } from './TestRunDialog';
import type { PromotionOverview } from '../../api/versionsClient';
import type { WorkflowGraph } from '../../domain/types';

/** Builds a one-node graph whose start node id is the given one, so two graphs can differ. */
function graph(startNodeId: string): WorkflowGraph {
  return { nodes: [{ nodeId: startNodeId, nodeType: 'control.start', properties: {} }], edges: [], startNodeId } as unknown as WorkflowGraph;
}

/** An overview whose Dev environment holds the given version (or nothing). */
function overview(devVersion: number | null): PromotionOverview {
  return {
    environments: [
      {
        environment: 'Dev',
        versionId: devVersion === null ? null : 'v-id',
        versionNumber: devVersion,
        promotedAtUtc: null,
        requiresSeparateApprover: false,
      },
    ],
    history: [],
  };
}

/**
 * Renders the dialog against a fake versions client.
 * @param devVersion The version live in Dev, or null for nothing promoted.
 * @param promotedGraph The promoted version's graph.
 * @param over Props to override.
 * @returns The spies.
 */
function setup(devVersion: number | null, promotedGraph: WorkflowGraph, over: Partial<TestRunDialogProps> = {}) {
  const onRun = vi.fn();
  const onPromote = vi.fn();
  const onClose = vi.fn();
  const versionsClient = {
    getPromotionOverview: vi.fn().mockResolvedValue(overview(devVersion)),
    getVersion: vi.fn().mockResolvedValue({ version: { versionNumber: devVersion ?? 0 }, graph: promotedGraph }),
  };
  render(<TestRunDialog workflowId="wf-1" canvasGraph={graph('a')} versionsClient={versionsClient} onRun={onRun} onPromote={onPromote} onClose={onClose} {...over} />);
  return { onRun, onPromote, onClose };
}

describe('TestRunDialog', () => {
  beforeEach(() => window.sessionStorage.clear());

  it('refuses invalid JSON, shows why, and sends nothing', async () => {
    const { onRun } = setup(3, graph('a'));
    const input = await screen.findByTestId('test-run-input');
    fireEvent.change(input, { target: { value: '{"a": ' } });
    fireEvent.click(screen.getByTestId('test-run-confirm'));
    expect(screen.getByTestId('test-run-input-error').textContent).toMatch(/Not valid JSON/);
    expect(onRun).not.toHaveBeenCalled();
  });

  it('runs with the typed JSON and remembers it for the next open', async () => {
    const { onRun } = setup(3, graph('a'));
    fireEvent.change(await screen.findByTestId('test-run-input'), { target: { value: '{"orderId":42}' } });
    fireEvent.click(screen.getByTestId('test-run-confirm'));
    expect(onRun).toHaveBeenCalledWith('{"orderId":42}');
    expect(window.sessionStorage.getItem('studio.testRunInput.wf-1')).toBe('{"orderId":42}');
  });

  it('pre-fills the last input and plain Enter on Run runs with it', async () => {
    window.sessionStorage.setItem('studio.testRunInput.wf-1', '{"remembered":true}');
    const { onRun } = setup(3, graph('a'));
    const input = (await screen.findByTestId('test-run-input')) as HTMLTextAreaElement;
    expect(input.value).toBe('{"remembered":true}');
    const run = screen.getByTestId('test-run-confirm');
    // Focus moves to Run in a passive effect that runs after the check settles; under CPU load it can
    // land a tick after the input appears, so wait for it rather than sampling once.
    await waitFor(() => expect(document.activeElement).toBe(run));
    fireEvent.click(run); // Enter on a focused button is a click
    expect(onRun).toHaveBeenCalledWith('{"remembered":true}');
  });

  it('warns when the canvas differs from the promoted version and offers Promote... or run anyway', async () => {
    const { onRun, onPromote } = setup(3, graph('b'));
    const warning = await screen.findByTestId('test-run-unsaved-warning');
    expect(warning.textContent).toMatch(/not in the version promoted to Dev \(v3\)/);
    fireEvent.click(screen.getByTestId('test-run-promote'));
    expect(onPromote).toHaveBeenCalledTimes(1);
    const anyway = screen.getByRole('button', { name: 'Run the promoted version anyway' });
    fireEvent.click(anyway);
    expect(onRun).toHaveBeenCalledWith('{}');
  });

  it('shows no warning when the canvas matches the promoted version', async () => {
    setup(3, graph('a'));
    await screen.findByTestId('test-run-input');
    expect(screen.queryByTestId('test-run-unsaved-warning')).toBeNull();
    expect(screen.getByRole('button', { name: 'Run' })).toBeTruthy();
  });

  it('when nothing is promoted offers the release page instead of an input or an error', async () => {
    const { onPromote, onRun } = setup(null, graph('a'));
    expect((await screen.findByTestId('test-run-nothing-promoted')).textContent).toMatch(/Nothing is promoted to Dev/);
    expect(screen.queryByTestId('test-run-input')).toBeNull();
    fireEvent.click(screen.getByTestId('test-run-open-release'));
    expect(onPromote).toHaveBeenCalledTimes(1);
    expect(onRun).not.toHaveBeenCalled();
  });

  it('still lets the author run when the promoted-version check itself fails', async () => {
    const versionsClient = { getPromotionOverview: vi.fn().mockRejectedValue(new Error('registry down')), getVersion: vi.fn() };
    const { onRun } = setup(3, graph('a'), { versionsClient });
    expect((await screen.findByText(/Could not check the promoted version \(registry down\)/)).textContent).toBeTruthy();
    fireEvent.click(screen.getByTestId('test-run-confirm'));
    expect(onRun).toHaveBeenCalledWith('{}');
  });
});
