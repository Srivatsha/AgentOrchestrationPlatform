/**
 * File: emailIntakeHelp.test.ts
 * Added 2026-11-20 (build-email-intake). Proves the "Start a workflow from an email inbox" help page is registered under Build,
 * covers each topic the chunk promises (the credential scope and where the login goes, the wizard, second-person approval, creating and
 * starting an intake, what happens to each message, the allow-list and size limits, refused messages, rate limits and the poll
 * floor, untrusted content, Microsoft 365 not available yet), and that "Add a connection" mentions the mailbox type and links to it.
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Email intake help', () => {
  const page = findGuidePage('start-a-workflow-from-an-email-inbox');
  const text = page?.markdown ?? '';

  it('is registered under Build with a title and the expected sections', () => {
    expect(page?.group).toBe('Build');
    expect(page?.title).toBe('Start a workflow from an email inbox');
    const headings = page?.headings.map((h) => h.text) ?? [];
    for (const h of ['What you need', 'Add the mailbox connection', 'Create and start an intake', 'What happens to each message', 'Attachments: allowed and refused', 'Rate limits and the poll floor']) expect(headings, h).toContain(h);
  });

  it('covers the credential scope, where the login goes, second-person approval and Microsoft 365', () => {
    expect(text).toContain('target type **Mailbox**');
    expect(text).toContain('There is no allowed-hosts list to keep');
    expect(text).toContain('click **Run test** on the connection');
    expect(text).not.toContain('Submit for approval to test');
    expect(text).not.toContain('Agent Hub > Connectors > Allowed hosts');
    expect(text).toContain('A **second person**');
    expect(text).toContain('**Microsoft 365 is not available yet**');
  });

  it('says what happens to each message, exactly once, keyword or move', () => {
    expect(text).toContain('exactly once');
    expect(text).toContain('**keyword**');
    expect(text).toContain('**move**');
  });

  it('states the limits, refusals, rate limits and the poll floor', () => {
    for (const s of ['15 MiB', '**20**', '25 MiB', 'macros', 'refused attachment never refuses the message', 'every 60 seconds', '120 messages a minute', '500 MiB']) expect(text, s).toContain(s);
  });

  it('says email is untrusted data and filters are not security', () => {
    expect(text).toContain('Email content is untrusted data');
    expect(text).toContain('Filters are a convenience, not security');
    expect(text).toContain('plain text');
  });

  it('is mentioned and linked from "Add a connection"', () => {
    const add = findGuidePage('add-a-connection')?.markdown ?? '';
    expect(add).toContain('## Mailbox (email)');
    expect(add).toContain('/help/start-a-workflow-from-an-email-inbox');
    expect(add).toContain('Microsoft 365 is not available yet');
  });
});
