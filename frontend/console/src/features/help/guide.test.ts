/**
 * File: guide.test.ts
 * Proves the guide's content and registry are sound: every page has a title and a group that exists in
 * the Console nav (or the two guide-only groups), heading anchors are unique within a page, no page
 * contains raw HTML tags, search matches titles and headings only, and every "?" link in the Console
 * points at a page or section that exists.
 */
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from '@/app/navConfig';
import { DEFAULT_GUIDE_SLUG, GUIDE_PAGES, findGuidePage, guideGroups, searchGuide } from './guide';

/** Every page source as raw text, to find the page headers' `help="..."` props. */
const SOURCES = import.meta.glob(['../*/*Page.tsx', '../runs/queues/*Page.tsx', '../release/pages/*.tsx', '../studio/pages/*.tsx'], {
  query: '?raw',
  import: 'default',
  eager: true,
}) as Record<string, string>;

describe('guide content', () => {
  it('has a title for every page and a default page that exists', () => {
    for (const page of GUIDE_PAGES) expect(page.title.length, page.slug).toBeGreaterThan(0);
    expect(findGuidePage(undefined)?.slug).toBe(DEFAULT_GUIDE_SLUG);
  });

  it('follows the Console nav groups, plus the guide-only Start here and Reference groups', () => {
    const labels = guideGroups().map((g) => g.label);
    for (const nav of NAV_GROUPS) expect(labels, nav.label).toContain(nav.label);
    expect(labels.filter((l) => !NAV_GROUPS.some((n) => n.label === l)).sort()).toEqual(['Reference', 'Start here']);
  });

  it('has a page for every Console nav link', () => {
    const slugs = GUIDE_PAGES.map((p) => p.slug);
    for (const slug of ['dashboard', 'workflow-studio', 'environments', 'runs', 'approvals', 'queues', 'projects', 'assets', 'personas', 'glossary']) {
      expect(slugs).toContain(slug);
    }
  });

  it('has unique heading anchors on each page', () => {
    for (const page of GUIDE_PAGES) {
      const ids = page.headings.map((h) => h.id);
      expect(new Set(ids).size, `${page.slug}: ${ids.join(', ')}`).toBe(ids.length);
    }
  });

  it('contains no raw HTML tags outside code', () => {
    for (const page of GUIDE_PAGES) {
      const withoutCode = page.markdown.replace(/```[\s\S]*?```/g, '').replace(/`[^`]*`/g, '');
      expect(withoutCode, page.slug).not.toMatch(/<\/?[a-zA-Z][^>]*>/);
    }
  });

  it('links only to guide pages and sections that exist', () => {
    for (const page of GUIDE_PAGES) {
      for (const match of page.markdown.matchAll(/\]\(\/help\/([a-z-]+)(?:#([a-z0-9-]+))?\)/g)) {
        const target = findGuidePage(match[1]);
        expect(target, `${page.slug} links to /help/${match[1]}`).toBeDefined();
        if (match[2]) expect(target!.headings.map((h) => h.id), `${page.slug} links to #${match[2]}`).toContain(match[2]);
      }
    }
  });
});

describe('searchGuide', () => {
  it('matches page titles and headings, every word of the query, case-insensitively', () => {
    const cancel = searchGuide('CANCEL');
    expect(cancel.some((h) => h.page.slug === 'runs' && h.heading?.id === 'cancel' && h.to === '/help/runs#cancel')).toBe(true);
    expect(searchGuide('queues').some((h) => h.page.slug === 'queues' && h.heading === null)).toBe(true);
    expect(searchGuide('zzzz-not-a-heading')).toEqual([]);
    expect(searchGuide('   ')).toEqual([]);
  });
});

describe('contextual help links', () => {
  it('every help prop on a page header names an existing page or section, and every Console area has one', () => {
    const used = new Set<string>();
    for (const [file, source] of Object.entries(SOURCES)) {
      for (const match of source.matchAll(/\bhelp="([^"]+)"/g)) {
        const [slug, section] = match[1].split('#');
        const page = findGuidePage(slug);
        expect(page, `${file} help="${match[1]}"`).toBeDefined();
        if (section) expect(page!.headings.map((h) => h.id)).toContain(section);
        used.add(slug);
      }
    }
    for (const slug of ['dashboard', 'runs', 'approvals', 'queues', 'projects', 'assets', 'personas', 'users', 'environments']) expect(used, slug).toContain(slug);
  });
});
