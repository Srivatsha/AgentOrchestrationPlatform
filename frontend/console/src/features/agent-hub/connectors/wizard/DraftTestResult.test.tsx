/**
 * File: DraftTestResult.test.tsx
 * Added 2026-11-19 (build-connection-wizard; control W22 of the threat model). Proves the result of a Draft test shows the
 * EXACT plain sentence of design 5.3 when the credential was not sent because the host is not allowed (from the server's
 * message and, when the server sent none, composed from the mode and the scope name), the "no allowed hosts set" addition,
 * the sent and failed sentences, the redacted preview, and the wording of a rejected call by whether the credential was sent.
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { connectionTest } from '@/shared/test/connectorFrameworkFixtures';
import { DraftTestResult } from './DraftTestResult';

const EXACT = 'This host is not allowed for credential orders-read; ask an Admin to allow it.';

/** A finished test with overrides. */
const done = (over: Parameters<typeof connectionTest>[0] = {}) => connectionTest({ status: 'Completed', resultCode: 'HTTP_STATUS', httpStatus: 401, elapsedMs: 40, ...over });

describe('DraftTestResult', () => {
  it('showsHostNotAllowedMessage: the exact sentence from the server', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed', credentialMessage: EXACT })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent(EXACT);
    expect(screen.getByText('The credential was not sent')).toBeInTheDocument();
  });

  it('showsHostNotAllowedMessage: composed exactly when the server sent no text', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message').textContent).toContain(EXACT);
  });

  it('adds the no-allowed-hosts sentence for a scope with no list', () => {
    render(<DraftTestResult test={done({ credentialMode: 'NoAllowedHosts' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent(`${EXACT} No allowed hosts are set for this credential yet.`);
  });

  it('says the credential was sent, and words a 401 as a credential rejection', () => {
    render(<DraftTestResult test={done({ credentialMode: 'Used' })} scope="orders-read" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent('was sent to this host, which is on its allowed list');
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('The server rejected the credential');
  });

  it('words a 401 as expected when the credential was not sent', () => {
    render(<DraftTestResult test={done({ credentialMode: 'HostNotAllowed' })} scope="orders-read" />);
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('The credential was not sent with this call');
  });

  it('showsNoAllowedHostsMessage: an ACTIVE revision with no allowed hosts gets the sentence and the tail, and no "Draft" wording', () => {
    render(<DraftTestResult test={done({ credentialMode: 'NoAllowedHosts' })} scope="orders-read" revisionStatus="Active" />);
    expect(screen.getByTestId('credential-message')).toHaveTextContent(`${EXACT} No allowed hosts are set for this credential yet.`);
    expect(screen.getByTestId('test-outcome')).not.toHaveTextContent('Draft');
    expect(screen.getByTestId('test-outcome')).toHaveTextContent('expected until an Admin allows this host');
  });

  it('says nothing about a credential when none was needed', () => {
    render(<DraftTestResult test={done({ resultCode: 'OK', httpStatus: 200, credentialMode: 'NotNeeded' })} scope={null} />);
    expect(screen.queryByTestId('credential-message')).not.toBeInTheDocument();
    expect(screen.getByText('Connection OK')).toBeInTheDocument();
  });

  it('shows the redacted preview as text', () => {
    render(<DraftTestResult test={done({ resultCode: 'OK', httpStatus: 200, previewJson: '{"items":["<string>"]}' })} scope={null} />);
    expect(screen.getByText(/never the values/)).toBeInTheDocument();
    expect(screen.getByTestId('test-preview')).toBeInTheDocument();
  });

  it('shows progress while the test is open, and nothing before one ran', () => {
    const { rerender, container } = render(<DraftTestResult test={null} scope={null} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<DraftTestResult test={connectionTest({ status: 'Running' })} scope={null} />);
    expect(screen.getByTestId('test-progress')).toHaveTextContent('Testing the connection');
  });
});
