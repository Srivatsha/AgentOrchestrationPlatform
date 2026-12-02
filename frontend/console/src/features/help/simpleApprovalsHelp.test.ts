/**
 * File: simpleApprovalsHelp.test.ts
 * Added 2026-12-02 (build-simple-approvals). Proves the help pages carry the one-person approval rule: Personas documents the "Approval rule" tab
 * (default on, Admin only, confirmation before turning it off, audited self-approval), and the agent, connector and environment pages no longer say
 * the author may never publish (the rule now follows the tenant setting).
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Simple approvals help', () => {
  it('documents the Approval rule on the Personas page', () => {
    const page = findGuidePage('personas');
    expect(page?.headings.map((h) => h.text)).toContain('Approval rule');
    const text = page?.markdown ?? '';
    expect(text).toContain('Require a second person to approve');
    expect(text).toContain('Approved by you (a second person is not required in this tenant)');
    expect(text).toContain('asks you to confirm');
  });

  it('points the agent, connector, project link and environment pages at the setting', () => {
    expect(findGuidePage('agent-hub')?.markdown).toContain('Having authored a tool the agent uses no longer stops you publishing the agent.');
    expect(findGuidePage('connectors')?.markdown).toContain('While your tenant requires a second person');
    expect(findGuidePage('connections')?.markdown).toContain('Require a second person');
    expect(findGuidePage('project-connections')?.markdown).toContain('approved together with the connection');
    expect(findGuidePage('environments')?.markdown).toContain('Require a second person');
  });
});
