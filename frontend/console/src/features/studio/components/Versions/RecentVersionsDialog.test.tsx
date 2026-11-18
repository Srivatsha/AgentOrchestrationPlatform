/**
 * File: RecentVersionsDialog.test.tsx
 * Component tests for Studio's small "restore a recent version" dialog with a fake versions client:
 * it lists only the latest few saves, restore needs a confirm step that warns about unsaved edits,
 * a confirmed restore hands the NEW version to the page and closes, and failures are shown.
 */
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { RECENT_VERSION_COUNT, RecentVersionsDialog } from './RecentVersionsDialog';
import type { IVersionsClient, VersionSummary } from '../../api/versionsClient';

/**
 * Builds a version summary.
 * @param n The version number.
 * @returns A complete summary.
 */
const v = (n: number): VersionSummary => ({
  versionId: `v-${n}`,
  versionNumber: n,
  status: 'Draft',
  authorId: 'u',
  authorDisplayName: 'Dev User',
  createdAtUtc: '2026-11-01T10:00:00',
  environments: [],
  isHead: n === 12,
});

/**
 * Renders the dialog over a fake client holding twelve versions.
 * @param over Overrides for the fake client and the unsaved-edits flag.
 * @returns The client and the close/restored spies.
 */
function setup(over: Partial<IVersionsClient> & { unsaved?: boolean } = {}) {
  const { unsaved = false, ...clientOver } = over;
  const client = {
    listVersions: vi.fn(async () => Array.from({ length: 12 }, (_, i) => v(12 - i))),
    restoreVersion: vi.fn(async () => ({ version: v(13), graph: { startNodeId: 'a', nodes: [], edges: [] } })),
    ...clientOver,
  } as unknown as IVersionsClient;
  const onRestored = vi.fn();
  const onClose = vi.fn();
  render(
    <MemoryRouter>
      <RecentVersionsDialog workflowId="wf" client={client} hasUnsavedChanges={unsaved} onRestored={onRestored} onClose={onClose} />
    </MemoryRouter>,
  );
  return { client, onRestored, onClose };
}

describe('RecentVersionsDialog', () => {
  it('lists only the latest few versions and links to the full history on the release page', async () => {
    setup();
    await screen.findByTestId('recent-version-12');
    expect(screen.getAllByRole('listitem')).toHaveLength(RECENT_VERSION_COUNT);
    expect(screen.getByRole('link', { name: /Full history/ }).getAttribute('href')).toBe('/release/workflows/wf?tab=versions');
  });

  it('needs a confirmation (warning about unsaved edits), then restores, hands over the new version and closes', async () => {
    const { client, onRestored, onClose } = setup({ unsaved: true });
    fireEvent.click((await screen.findByTestId('recent-version-11')).querySelector('button')!);
    expect(client.restoreVersion).not.toHaveBeenCalled();
    expect(screen.getByText(/Unsaved edits in the editor will be replaced/)).toBeTruthy();
    fireEvent.click(screen.getByText('Confirm restore'));
    await waitFor(() => expect(onRestored).toHaveBeenCalledTimes(1));
    expect(client.restoreVersion).toHaveBeenCalledWith('wf', 'v-11');
    expect(onClose).toHaveBeenCalled();
  });

  it('shows a restore failure and stays open', async () => {
    const { onClose } = setup({
      restoreVersion: vi.fn(async () => {
        throw new Error('Registry said no.');
      }),
    });
    fireEvent.click((await screen.findByTestId('recent-version-12')).querySelector('button')!);
    fireEvent.click(screen.getByText('Confirm restore'));
    expect((await screen.findByRole('alert')).textContent).toBe('Registry said no.');
    expect(onClose).not.toHaveBeenCalled();
  });
});
