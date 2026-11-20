/**
 * File: BrowserEvidence.test.tsx
 * Added 2026-11-19 (build-browser-engine). Tests for the browser evidence in step details: ids found in the output
 * (`evidence`, `imageRef`, `traceRef`) and in a failure message ("Evidence: ..."), screenshots shown inline through the
 * authenticated artifact client, the trace download offered to tenant Admins only, a plain message for a 404, and no
 * image request without `artifacts.download`.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { PERMISSIONS } from '@/features/auth/permissions';
import { fakeArtifactClient, renderFramework } from '@/shared/test/connectorFrameworkFixtures';
import { BrowserEvidence, findBrowserEvidence } from './BrowserEvidence';

const A = '11111111-2222-3333-4444-555555555551';
const B = '11111111-2222-3333-4444-555555555552';
const T = '11111111-2222-3333-4444-555555555553';

const MEMBER = [PERMISSIONS.artifactsDownload];
const ADMIN = [PERMISSIONS.artifactsDownload, PERMISSIONS.personasManage];

beforeEach(() => {
  URL.createObjectURL = vi.fn(() => 'blob:screenshot');
  URL.revokeObjectURL = vi.fn();
});

describe('findBrowserEvidence', () => {
  it('reads evidence ids, an image reference and a trace reference from the output', () => {
    const out = JSON.stringify({ evidence: [A, 'not-an-id'], imageRef: B, traceRef: T.toUpperCase(), untrusted: true });
    expect(findBrowserEvidence(out, false, [])).toEqual({ screenshots: [A, B], trace: T });
  });

  it('reads the ids a failure message ends with and removes duplicates', () => {
    const msg = `BROWSER_ELEMENT_NOT_FOUND: The element was not found. Evidence: ${A}, ${B}.`;
    expect(findBrowserEvidence(JSON.stringify({ evidence: [A] }), false, [msg, null])).toEqual({ screenshots: [A, B], trace: null });
  });

  it('ignores shortened or non-JSON output and a step with no evidence', () => {
    expect(findBrowserEvidence(`{"evidence":["${A}"`, true, [])).toEqual({ screenshots: [], trace: null });
    expect(findBrowserEvidence('plain text', false, [])).toEqual({ screenshots: [], trace: null });
    expect(findBrowserEvidence(null, false, [])).toEqual({ screenshots: [], trace: null });
    expect(findBrowserEvidence('{"rows":[]}', false, [])).toEqual({ screenshots: [], trace: null });
  });
});

describe('BrowserEvidence', () => {
  it('renders nothing for a step without evidence', () => {
    renderFramework(<BrowserEvidence evidence={{ screenshots: [], trace: null }} />, { codes: ADMIN });
    expect(screen.queryByTestId('browser-evidence')).not.toBeInTheDocument();
  });

  it('shows a screenshot inline from the authenticated artifact client', async () => {
    const artifactClient = fakeArtifactClient({ download: vi.fn().mockResolvedValue(new Blob(['png'], { type: 'image/png' })) });
    renderFramework(<BrowserEvidence evidence={{ screenshots: [A], trace: null }} />, { codes: MEMBER, clients: { artifactClient } });
    const img = await screen.findByRole('img', { name: 'Browser screenshot 1 of this step' });
    expect(img).toHaveAttribute('src', 'blob:screenshot');
    expect(artifactClient.download).toHaveBeenCalledWith(A);
  });

  it('says plainly that evidence is not available on a 404, without saying why', async () => {
    const artifactClient = fakeArtifactClient({ download: vi.fn().mockRejectedValue(new ApiError('Not found', 404, 'not-found')) });
    renderFramework(<BrowserEvidence evidence={{ screenshots: [A], trace: null }} />, { codes: MEMBER, clients: { artifactClient } });
    expect(await screen.findByTestId('browser-screenshot-error')).toHaveTextContent(/not available.*expired.*outside what you can access/);
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
  });

  it('does not fetch screenshots without artifacts.download', () => {
    const artifactClient = fakeArtifactClient();
    renderFramework(<BrowserEvidence evidence={{ screenshots: [A], trace: null }} />, { codes: [], clients: { artifactClient } });
    expect(screen.getByTestId('browser-evidence-no-permission')).toBeInTheDocument();
    expect(artifactClient.download).not.toHaveBeenCalled();
  });

  it('offers the trace download to a tenant Admin', async () => {
    const artifactClient = fakeArtifactClient({ download: vi.fn().mockResolvedValue(new Blob(['zip'], { type: 'application/zip' })) });
    renderFramework(<BrowserEvidence evidence={{ screenshots: [], trace: T }} />, { codes: ADMIN, clients: { artifactClient } });
    fireEvent.click(await screen.findByRole('button', { name: 'Download trace (Admin only)' }));
    await waitFor(() => expect(artifactClient.download).toHaveBeenCalledWith(T));
  });

  it('hides the trace link from anyone who is not a tenant Admin', () => {
    renderFramework(<BrowserEvidence evidence={{ screenshots: [], trace: T }} />, { codes: MEMBER });
    expect(screen.queryByTestId('browser-trace')).not.toBeInTheDocument();
    expect(screen.queryByTestId('browser-evidence')).not.toBeInTheDocument();
  });

  it('words a trace download that the server answers with 404', async () => {
    const artifactClient = fakeArtifactClient({ download: vi.fn().mockRejectedValue(new ApiError('Not found', 404, 'not-found')) });
    renderFramework(<BrowserEvidence evidence={{ screenshots: [], trace: T }} />, { codes: ADMIN, clients: { artifactClient } });
    fireEvent.click(await screen.findByRole('button', { name: 'Download trace (Admin only)' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(/not available/);
  });
});
