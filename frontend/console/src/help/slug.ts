/**
 * File: slug.ts
 * Added 2026-11-08 (build-user-docs). Turns heading text into URL-safe anchor ids and pulls the
 * headings out of a Markdown source. The renderer (`MarkdownView`) and the table of contents / search
 * both use these functions, so a heading's anchor, its deep link (`/help/runs#cancel`) and its table
 * of contents entry can never disagree.
 */

/** One heading found in a guide page. */
export interface GuideHeading {
  /** 2 or 3 (the page title, level 1, is not listed). */
  readonly level: 2 | 3;
  /** The heading text without Markdown markers. */
  readonly text: string;
  /** The anchor id, equal to the `id` the renderer puts on the heading. */
  readonly id: string;
}

/**
 * Makes an anchor id from heading text.
 * @param text The visible heading text.
 * @returns Lower-case words joined by hyphens, with punctuation removed ("Run again" becomes "run-again").
 * @remarks
 * Steps:
 * 1. Lower-case and trim.
 * 2. Drop everything except letters, digits, spaces and hyphens.
 * 3. Collapse runs of spaces or hyphens into a single hyphen.
 */
export function slugify(text: string): string {
  return text
    .toLowerCase()
    .trim()
    .replace(/[^a-z0-9 -]/g, '')
    .replace(/[ -]+/g, '-')
    .replace(/^-+|-+$/g, '');
}

/**
 * Removes inline Markdown markers from heading text so it reads (and slugs) like the rendered text.
 * @param raw Heading text as written, possibly with backticks, emphasis or links.
 * @returns Plain text.
 */
export function plainHeadingText(raw: string): string {
  return raw
    .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/[`*_]/g, '')
    .trim();
}

/**
 * Lists the level 2 and 3 headings of a Markdown source, in order.
 * @param markdown The page source.
 * @returns The headings, skipping anything inside fenced code blocks.
 * @remarks
 * Steps:
 * 1. Walk the source line by line, toggling a flag on each fence line.
 * 2. Outside fences, match `##` and `###` lines.
 * 3. Strip inline markers and compute the anchor id for each.
 */
export function extractHeadings(markdown: string): GuideHeading[] {
  const headings: GuideHeading[] = [];
  let inFence = false;
  for (const line of markdown.split(/\r?\n/)) {
    if (line.trimStart().startsWith('```')) {
      inFence = !inFence;
      continue;
    }
    if (inFence) continue;
    const match = /^(#{2,3})\s+(.+?)\s*#*\s*$/.exec(line);
    if (!match) continue;
    const text = plainHeadingText(match[2]);
    headings.push({ level: match[1].length === 2 ? 2 : 3, text, id: slugify(text) });
  }
  return headings;
}

/**
 * Reads the page title: the text of the first level 1 heading.
 * @param markdown The page source.
 * @returns The title, or an empty string when the page has none.
 */
export function extractTitle(markdown: string): string {
  const match = /^#\s+(.+?)\s*$/m.exec(markdown);
  return match ? plainHeadingText(match[1]) : '';
}
