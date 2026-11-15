/**
 * File: TruncatedText.tsx
 * Added 2026-11-15 (build-connector-operations-catalog). A one-line table cell value that truncates with an ellipsis.
 * The full text is in the `title` (mouse hover) and the element is focusable (`tabIndex=0`), so keyboard users reach the
 * same tooltip on focus and assistive tech can read the whole text.
 */

/**
 * One truncated line.
 * @param props `text` is the full text; `maxWidthClass` is a Tailwind max-width class (default `max-w-md`).
 * @returns A focusable block that clips to one line and carries the full text as its title.
 */
export function TruncatedText({ text, maxWidthClass = 'max-w-md' }: { text: string; maxWidthClass?: string }) {
  return (
    <span tabIndex={0} title={text} className={`block truncate text-ink-soft focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus ${maxWidthClass}`}>
      {text}
    </span>
  );
}
