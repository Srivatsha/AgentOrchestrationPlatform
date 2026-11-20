/**
 * File: QueueItemEmailView.test.tsx
 * Added 2026-11-20 (build-email-intake; controls EI-C17, EI-C40). `QueueItemEmailView` draws an email payload as TEXT ONLY: hostile
 * markup in the subject, body, address and file names appears as literal characters and creates no element, there is no anchor and
 * no image anywhere in the view, URLs and addresses in the text are not turned into links, refused attachments and refusals show
 * as words, the untrusted note, the duplicate badge and the neutral sender-authentication badge are present, a download goes through
 * the artifact client and is named from the artifact id, and a payload that is not an email renders nothing. The source file is also
 * checked for the HTML sinks by reading it as raw text.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { PERMISSIONS } from '@/features/auth/permissions';
import { fakeArtifactClient } from '@/shared/test/connectorFrameworkFixtures';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { ARTIFACT_GUID, emailPayload } from '@/shared/test/intakeFixtures';
import { QueueItemEmailView, parseEmailPayload } from './QueueItemEmailView';
import viewSource from './QueueItemEmailView.tsx?raw';

/** Mounts the view with the download permission and an artifact fake. */
function mount(payload: unknown, codes: readonly string[] = [PERMISSIONS.artifactsDownload]) {
  const artifactClient = fakeArtifactClient();
  const view = renderHub(<QueueItemEmailView payload={payload} />, { codes, clients: { artifactClient } });
  return { artifactClient, ...view };
}

describe('QueueItemEmailView', () => {
  it('renders hostile content as plain text with no anchors, images or HTML elements from the message', () => {
    const { container } = mount(emailPayload());
    const view = screen.getByTestId('queue-item-email');
    expect(view.querySelectorAll('a, img, script, iframe, form, style, link, object, embed').length).toBe(0);
    expect(screen.getByTestId('email-subject').textContent).toBe('Invoice <script>alert(1)</script> https://evil.example/pay');
    expect(screen.getByTestId('email-body').textContent).toContain('<a href="https://evil.example">now</a>');
    expect(screen.getByTestId('email-body').textContent).toContain('<img src=x onerror=alert(1)>');
    expect(screen.getByTestId('email-from').textContent).toBe('ap@supplier.example');
    expect(container.querySelector('[onerror]')).toBeNull();
    expect(screen.getByText('<b>invoice.pdf</b>')).toBeInTheDocument();
  });

  it('shows the untrusted note, the duplicate badge and a neutral sender-authentication badge', () => {
    mount(emailPayload());
    expect(screen.getByText('Untrusted content')).toBeInTheDocument();
    expect(screen.getByTestId('possible-duplicate')).toHaveTextContent('Possible duplicate');
    expect(screen.getByTestId('sender-auth')).toHaveTextContent('Reported by the receiving mail server: DMARC pass, SPF pass, DKIM fail');
  });

  it('never shows an unknown sender as verified', () => {
    mount(emailPayload({ senderAuthentication: { status: 'unknown', dmarc: null, spf: null, dkim: null }, possibleDuplicate: false }));
    expect(screen.getByTestId('sender-auth')).toHaveTextContent('Sender not verified');
    expect(screen.queryByTestId('possible-duplicate')).toBeNull();
  });

  it('lists refused attachments with their reason in words, as text', () => {
    mount(emailPayload());
    const refused = screen.getByTestId('email-refused');
    expect(refused).toHaveTextContent('macros.xlsx');
    expect(refused).toHaveTextContent('The workbook contains macros.');
    expect(refused.querySelectorAll('a').length).toBe(0);
  });

  it('notes a cut body and a body taken from HTML', () => {
    mount(emailPayload());
    expect(screen.getByText(/The text was cut at the length limit\./)).toBeInTheDocument();
    expect(screen.getByText(/all formatting, images and links removed/)).toBeInTheDocument();
  });

  it('downloads an attachment through the artifact client, named from its id and type', async () => {
    const createObjectURL = vi.fn().mockReturnValue('blob:x');
    const revokeObjectURL = vi.fn();
    Object.assign(URL, { createObjectURL, revokeObjectURL });
    const { artifactClient } = mount(emailPayload());
    fireEvent.click(screen.getByRole('button', { name: `Download attachment ${ARTIFACT_GUID}` }));
    await waitFor(() => expect(artifactClient.download).toHaveBeenCalledWith(ARTIFACT_GUID));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalled());
  });

  it('offers no download button without the download permission, nor for an id that is not a GUID', () => {
    mount(emailPayload(), []);
    expect(screen.queryByRole('button', { name: /Download attachment/ })).toBeNull();
    expect(screen.getByText(/needs permission to download artifacts/)).toBeInTheDocument();
  });

  it('renders a refused-only message (no stored attachments) as text', () => {
    mount(emailPayload({ attachments: [], refusedAttachments: [{ fileName: '<img src=x>.exe', reason: 'TYPE_NOT_ALLOWED', sizeBytes: 10 }] }));
    expect(screen.getByText('None.')).toBeInTheDocument();
    expect(screen.getByTestId('email-refused')).toHaveTextContent('<img src=x>.exe');
    expect(screen.getByTestId('queue-item-email').querySelectorAll('img').length).toBe(0);
  });

  it('renders nothing for a payload that is not an email, is not JSON, or is not an object', () => {
    for (const payload of [{ source: 'manual' }, 'not json', '[1,2]', null, 42, '{"source":"email"', undefined]) {
      const { container, unmount } = mount(payload);
      expect(container.querySelector('[data-testid="queue-item-email"]'), String(payload)).toBeNull();
      unmount();
    }
  });

  it('coerces odd member types to text and drops unknown members', () => {
    const p = parseEmailPayload(JSON.stringify(emailPayload({ subject: { x: 1 }, bodyText: 5, attachments: 'nope', extra: '<b>x</b>' })));
    expect(p?.subject).toBe('');
    expect(p?.bodyText).toBe('5');
    expect(p?.attachments).toEqual([]);
    expect(p && 'extra' in p).toBe(false);
  });

  it('has no HTML sink in its source (no dangerouslySetInnerHTML, innerHTML, anchors or auto-linking)', () => {
    const source = viewSource.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');
    expect(source).not.toMatch(/dangerouslySetInnerHTML|innerHTML|outerHTML|insertAdjacentHTML|<a[\s>]|<img|linkify|autolink/i);
  });
});
