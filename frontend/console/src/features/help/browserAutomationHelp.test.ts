/**
 * File: browserAutomationHelp.test.ts
 * Added 2026-11-19 (build-browser-engine). Proves the Browser automation help page is registered under Build, covers the
 * topics users need (sessions, outbound hosts, secure text and the allowed-host rule, evidence and masking, limits, MFA and
 * CAPTCHA, the engine switch) and is linked from the connectors and Agent Hub pages; and that Web Navigator is still said to
 * be Planned on the templates page.
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Browser automation help', () => {
  const page = findGuidePage('browser-automation');

  it('is registered under Build with the topics users need', () => {
    expect(page?.group).toBe('Build');
    const headings = page!.headings.map((h) => h.id);
    for (const id of ['sessions', 'outbound-hosts', 'secure-text-and-the-allowed-host-rule', 'evidence-and-masking', 'limits']) expect(headings).toContain(id);
    expect(page!.markdown).toMatch(/Multi-factor sign-in and CAPTCHA are not supported/);
    expect(page!.markdown).toMatch(/engine must be switched on/i);
  });

  it('is linked from the connectors and Agent Hub pages', () => {
    expect(findGuidePage('connectors')?.markdown).toContain('/help/browser-automation');
    expect(findGuidePage('agent-hub')?.markdown).toContain('/help/browser-automation');
  });

  it('keeps Web Navigator Planned on the templates page', () => {
    const md = findGuidePage('start-from-a-template')!.markdown;
    expect(md).toMatch(/\| Web Navigator \|[^|]*\| Planned \|/);
    expect(md).toMatch(/Web Navigator\*\* stays \*\*Planned\*\*/);
  });
});
