/**
 * File: addConnectionHelp.test.ts
 * Added 2026-11-19 (build-connection-wizard). Proves the "Add a connection" help page is registered under Build, has a
 * section per type (REST API, SQL Server, the coming-soon types), documents the binding rule (no allowed-hosts list), the early
 * "Submit for approval to test" and the credentialed draft test sentence, the one approval and the tools-after-approval rule, and that the older definition-first pages point
 * to the wizard instead of presenting the definition as the way to start.
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Add a connection help', () => {
  const page = findGuidePage('add-a-connection');

  it('is registered under Configure with a section per type', () => {
    expect(page?.group).toBe('Configure');
    expect(page?.title).toBe('Add a connection');
    const headings = page?.headings.map((h) => h.text) ?? [];
    for (const h of ['The five steps', 'Sign-in: logins by name', 'Browser (website)', 'One approval', 'Where a credential goes', 'REST API', 'SQL Server', 'Other types']) expect(headings, h).toContain(h);
  });

  it('documents the draft test sentence, the approval rule and tools after approval', () => {
    const text = page?.markdown ?? '';
    expect(text).toContain('The credential orders-read was not sent: it goes only to the server of a connection a second person approved.');
    expect(text).toContain('You prepared or submitted this connection, so someone else must approve it.');
    expect(text).toContain('Approved by you (a second person is not required in this tenant)');
    expect(text).toContain('Link this connection to a project when I submit it');
    expect(text).not.toContain('helped author it');
    expect(text).toContain('Tools come after approval');
    expect(text).toContain('Choose at least one table or view in Discover');
    expect(text).toContain('This login can write data. Use a read-only login.');
    expect(text).toContain('Development only');
    expect(text).toContain('Query cost limit');
  });

  it('explains the binding rule and the early submit, and no longer mentions an allowed-hosts list to keep', () => {
    const text = page?.markdown ?? '';
    expect(text).toContain('a credential is sent only to the server of a connection that a second person approved');
    expect(text).toContain('Run test submits the draft');
    expect(text).not.toContain('offers **Submit for approval to test**');
    expect(text).toContain('Waiting for Discover');
    expect(text).toContain('There is no list of allowed hosts to keep');
    expect(text).toContain('nothing is saved');
    expect(text).not.toMatch(/Connectors > Allowed hosts|needs an allowed-hosts list|No allowed hosts are set/);
  });

  it('documents editing a live SQL Server connection and draft tools (revision 2)', () => {
    const text = page?.markdown ?? '';
    expect(text).toContain('Edit (new draft)');
    expect(text).toContain('Generate draft tools');
    expect(text).toContain('Wait for the running test or discovery to finish, then save again.');
    expect(findGuidePage('connections')?.markdown).toContain('Edit (new draft)');
  });

  it('is linked from the definition-first pages', () => {
    for (const slug of ['connectors', 'connections', 'import-connector', 'agent-hub', 'connect-a-database']) {
      expect(findGuidePage(slug)?.markdown, slug).toContain('/help/add-a-connection');
    }
  });
});
