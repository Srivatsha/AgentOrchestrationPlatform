/**
 * File: slug.test.ts
 * Proves the anchor and heading helpers the guide's table of contents, search and deep links share:
 * slugs are stable, headings inside code fences are ignored, and the title is the first level 1 heading.
 */
import { describe, expect, it } from 'vitest';
import { extractHeadings, extractTitle, slugify } from './slug';

describe('slugify', () => {
  it('lower-cases, drops punctuation and joins words with hyphens', () => {
    expect(slugify('Run again')).toBe('run-again');
    expect(slugify("What's new? (Part 2)")).toBe('whats-new-part-2');
    expect(slugify('  Cancel  ')).toBe('cancel');
  });
});

describe('extractHeadings', () => {
  it('lists level 2 and 3 headings with their ids, ignoring the title and fenced code', () => {
    const md = ['# Title', '## First `code` heading', '### Sub', '```', '## Not a heading', '```', '## Last'].join('\n');
    expect(extractHeadings(md)).toEqual([
      { level: 2, text: 'First code heading', id: 'first-code-heading' },
      { level: 3, text: 'Sub', id: 'sub' },
      { level: 2, text: 'Last', id: 'last' },
    ]);
  });
});

describe('extractTitle', () => {
  it('reads the first level 1 heading, or an empty string', () => {
    expect(extractTitle('intro\n# The title\n## Next')).toBe('The title');
    expect(extractTitle('## only a section')).toBe('');
  });
});
