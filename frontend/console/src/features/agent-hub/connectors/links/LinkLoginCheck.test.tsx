/**
 * File: LinkLoginCheck.test.tsx
 * Added 2026-11-27 (build-project-connections-b, link login read-only rule). Component tests of the login status line, the Check this login
 * button and the blocked approval inside the link approval panel, with the link client faked: each verdict's words, the check posting, showing
 * "Checking the login...", polling to completion and refreshing the verdict, the button off for each cannot-check reason, hidden for a
 * non-relational connection, Approve off with the blocked sentence, a 409 WRITABLE_LOGIN_NOT_ALLOWED from Approve and a 429 from the check worded.
 */
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import type { LinkLoginCheck } from '@/shared/api/IProjectLinksClient';
import { renderHub } from '@/shared/test/agentHubFixtures';
import { LINK_REV_PENDING, fakeLinksClient, revisionView } from '@/shared/test/projectLinksFixtures';
import { LinkApprovalDialog } from './LinkApprovalPanel';

const BLOCKED = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";

/** A check block, overridable. */
function check(over: Partial<LinkLoginCheck> = {}): LinkLoginCheck {
  return { verdict: 'readOnly', checkedAt: '2026-11-27T09:00:00Z', jobOpen: false, canCheck: true, cannotCheckCode: null, ...over };
}

/** Mounts the panel over a fake client with a short poll. */
function mount(links = fakeLinksClient()) {
  renderHub(<LinkApprovalDialog revisionId={LINK_REV_PENDING} onClose={vi.fn()} onDecided={vi.fn()} pollMs={5} />, { clients: { projectLinksClient: links } });
  return links;
}

/** A client whose revision view returns the given check. */
function withCheck(c: LinkLoginCheck, extra: Parameters<typeof revisionView>[0] = {}) {
  return fakeLinksClient({ getRevision: vi.fn(async () => revisionView({ loginCheck: c, ...extra })) });
}

describe('Link login check', () => {
  it.each([
    ['readOnly', /Login: read-only \(checked /],
    ['canWrite', /Login: can change data \(checked /],
    ['unchecked', /Login: could not be checked fully \(checked /],
  ] as const)('words the %s verdict', async (verdict, words) => {
    mount(withCheck(check({ verdict })));
    expect(await screen.findByTestId('login-check-status')).toHaveTextContent(words);
  });

  it('says not checked yet', async () => {
    mount(withCheck(check({ verdict: 'notChecked', checkedAt: null })));
    expect((await screen.findByTestId('login-check-status')).textContent).toBe('Login: not checked yet');
  });

  it('posts a check, shows checking, polls to completion and refreshes the verdict', async () => {
    let call = 0;
    const links = fakeLinksClient({
      getRevision: vi.fn(async () => revisionView({ loginCheck: call++ === 0 ? check({ verdict: 'notChecked', checkedAt: null }) : check({ verdict: 'readOnly' }) })),
      getLoginCheck: vi
        .fn()
        .mockResolvedValueOnce({ status: 'Running', outcomeCode: null, message: null, checkedAt: null, verdict: 'none' })
        .mockResolvedValue({ status: 'Completed', outcomeCode: null, message: null, checkedAt: '2026-11-27T10:00:00Z', verdict: 'readOnly' }),
    });
    mount(links);
    fireEvent.click(await screen.findByRole('button', { name: 'Check this login' }));
    const busy = await screen.findByRole('button', { name: 'Checking the login…' });
    expect(busy).toBeDisabled();
    expect(links.requestLoginCheck).toHaveBeenCalledWith(LINK_REV_PENDING);
    await waitFor(() => expect(screen.getByTestId('login-check-status')).toHaveTextContent('Login: read-only'));
    expect(links.getLoginCheck).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('button', { name: 'Check this login' })).toBeEnabled();
  });

  it.each([
    ['JOB_OPEN', 'Another check or test is running on this connection. Try again in a minute.'],
    ['CONNECTION_NOT_ACTIVE', 'The connection must be approved first.'],
    ['LINK_LOGIN_NOT_AVAILABLE', 'This request has no login to check.'],
    ['CONNECTION_ARCHIVED', 'The connection is archived.'],
  ] as const)('turns the button off with the reason %s', async (code, words) => {
    mount(withCheck(check({ canCheck: false, cannotCheckCode: code })));
    expect(await screen.findByTestId('login-check-reason')).toHaveTextContent(words);
    expect(screen.getByRole('button', { name: 'Check this login' })).toBeDisabled();
  });

  it('hides the line and the button for a connection that is not relational', async () => {
    mount(withCheck(check({ canCheck: false, cannotCheckCode: 'NOT_RELATIONAL', verdict: 'notChecked' })));
    await screen.findByTestId('link-approval');
    await screen.findByRole('button', { name: 'Approve' });
    expect(screen.queryByTestId('login-check')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Check this login' })).toBeNull();
  });

  it('turns Approve off and shows the blocked sentence', async () => {
    mount(withCheck(check({ verdict: 'canWrite' }), { approvalBlocked: true, approvalBlockedCode: 'WRITABLE_LOGIN_NOT_ALLOWED', approvalBlockedMessage: BLOCKED }));
    expect(await screen.findByTestId('approval-blocked')).toHaveTextContent(BLOCKED);
    expect(screen.getByRole('button', { name: 'Approve' })).toBeDisabled();
  });

  it('words a 409 WRITABLE_LOGIN_NOT_ALLOWED from Approve', async () => {
    const err = Object.assign(new ApiError('Conflict', 409, 'unknown', 'WRITABLE_LOGIN_NOT_ALLOWED'), { detail: BLOCKED });
    const links = fakeLinksClient({ approve: vi.fn().mockRejectedValue(err) });
    mount(links);
    fireEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    expect(await screen.findByTestId('decision-failure')).toHaveTextContent(BLOCKED);
  });

  it('words a 429 from the check request', async () => {
    const err = new ApiError('Too many', 429, 'unknown', 'LINK_LOGIN_CHECK_RATE_LIMITED');
    const links = fakeLinksClient({ requestLoginCheck: vi.fn().mockRejectedValue(err) });
    mount(links);
    fireEvent.click(await screen.findByRole('button', { name: 'Check this login' }));
    expect(await screen.findByTestId('login-check-failure')).toHaveTextContent('Too many checks just now. Wait a few minutes and try again.');
  });
});
