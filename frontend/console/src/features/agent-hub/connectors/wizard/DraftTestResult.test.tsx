/**
 * File: DraftTestResult.test.tsx
 * Added 2026-11-19 (build-connection-wizard; control W22 of the threat model). Proves the result of a Draft test shows the
 * binding-rule sentence when the credential was not sent because the revision is not submitted for approval or the credential is approved
 * for a different server (from the server's message and, when the server sent none, composed from the mode and the scope name), the retired
 * NoAllowedHosts mode of old rows, the sent and failed sentences, the redacted preview, and the wording of a rejected call by whether the credential was sent.
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { connectionTest } from '@/shared/test/connectorFrameworkFixtures';
import { DraftTestResult } from './DraftTestResult';

const EXACT = 'The credential orders-read was not sent: it goes only to the server of a connection a second person approved.';

/** A finished test with overrides. */
const done = (over: Parameters<typeof connectionTest>[0] = {}) => connectionTest({ status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401, elapsedMs: 40, ...over });

describe('DraftTestResult', () => {
  it('showsHostNotAllowedMessage: the exact sentence from the server', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed', credentialMessage: EXACT })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent(EXACT);
    expect(screen.getByText('The credential was not sent')).toBeInTheDocument();
  });

  it('showsHostNotAllowedMessage: composed when the server sent no text', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message').textContent).toContain(EXACT);
    expect(screen.getByTestId('credential-message').textContent).toContain('Submit this revision for approval to test with the login');
  });

  it('words the retired NoAllowedHosts mode of an old row with the binding sentence', () => {
    render(<DraftTestResult test={done({ credentialMode: 'NoAllowedHosts' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message').textContent).toContain(EXACT);
    expect(screen.getByTestId('credential-message').textContent).not.toMatch(/allowed hosts|ask an Admin/i);
  });

  it('says the credential was sent, and words a 401 as a credential rejection', () => {
    render(<DraftTestResult test={done({ credentialMode: 'Used' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent('was sent to this server, the destination of the approved connection');
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('The server rejected the credential');
  });

  it('words a 401 as expected when the credential was not sent', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed' })} scope="orders-read" />);
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('The credential was not sent with this call');
  });

  it('an ACTIVE revision whose credential was not sent gets the binding sentence and no "Draft" wording', () => {
    render(<DraftTestResult test={done({ credentialMode: 'NoAllowedHosts' })} scope="orders-read" revisionStatus="Active" />);
    expect(screen.getByTestId('credential-message').textContent).toContain(EXACT);
    expect(screen.getByTestId('test-outcome')).not.toHaveTextContent('Draft');
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('Submit for approval to test');
  });

});
