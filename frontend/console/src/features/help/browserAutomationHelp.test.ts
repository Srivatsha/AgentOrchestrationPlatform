/**
 * File: browserAutomationHelp.test.ts
 * Added 2026-11-19 (build-browser-engine). Proves the Browser automation help page is registered under Build, covers the
 * topics users need (sessions, where a page may go, secure text from a Credential asset, evidence and masking, limits, MFA and
 * CAPTCHA, the engine switch) and is linked from the connectors and Agent Hub pages; and that Web Navigator is listed as
 * Available on the templates page (it was Planned until build-starter-agents phase 2).
 */
import { describe, expect, it } from 'vitest';
import { findGuidePage } from './guide';

describe('Browser automation help', () => {
  const page = findGuidePage('browser-automation');

  it('is registered under Build with the topics users need', () => {
    expect(page?.group).toBe('Build');
    const headings = page!.headings.map((h) => h.id);
    for (const id of ['sessions', 'where-a-page-may-go', 'secure-text-a-credential-asset', 'evidence-and-masking', 'limits']) expect(headings).toContain(id);
    expect(page!.markdown).toMatch(/Multi-factor sign-in and CAPTCHA are not supported/);
    expect(page!.markdown).toMatch(/engine must be switched on/i);
  });

  it('explains the browser crash rule: retried by the step settings, not after a click unless ticked, sign-in clicks count', () => {
    const md = page!.markdown;
    expect(page!.headings.map((h) => h.id)).toContain('if-the-browser-crashes');
    expect(md).toContain('Retry after a browser crash, even after a click');
    expect(md).toContain('**Max attempts** and **Backoff** settings');
    expect(md).toContain('**already clicked or submitted**');
    expect(md).toContain('is **not retried**');
    expect(md).toContain('**Sign-in clicks count**');
  });

  it('explains the Credential asset for secure text, never a secret box, and no allowed-host list', () => {
    const md = page!.markdown;
    expect(md).toContain('**Credential asset**');
    expect(md).toContain('same idea as a credential asset in UiPath');
    expect(md).toContain('The **model never chooses** the asset');
    expect(md).toContain('only on the browser connection');
    expect(md).not.toMatch(/allowed-host rule|allowed hosts list/i);
    expect(findGuidePage('assets')?.markdown).toContain('/help/browser-automation');
  });

  it('is linked from the connectors and Agent Hub pages', () => {
    expect(findGuidePage('connectors')?.markdown).toContain('/help/browser-automation');
    expect(findGuidePage('agent-hub')?.markdown).toContain('/help/browser-automation');
  });

  it('lists Web Navigator as Available on the templates page (build-starter-agents phase 2)', () => {
    const md = findGuidePage('start-from-a-template')!.markdown;
    expect(md).toMatch(/\| Web Navigator \|[^|]*\| Available \|/);
    expect(md).toContain('/help/template-web-navigator');
  });
});
