/**
 * File: ItemErrorText.tsx
 * A queue item's last error as plain text (moved out of QueueItemsPanel on 2026-11-28 so the item detail can share it without a circular import). React renders the string as
 * text (never HTML); a long one is cut with an ellipsis, the full text is the tooltip, and "Show more" / "Show less" expands it in place.
 */
import { useState } from 'react';

/** Longest error shown before the text is cut and an expand control appears. */
export const ERROR_PREVIEW_CHARS = 120;

/**
 * Shows an error message as plain text with an expand control when it is long.
 * @param text The error message, or null/empty for none.
 * @remarks Steps: nothing to show gives a dash; text up to the limit is shown whole; longer text is cut at the limit with an ellipsis until "Show more" is pressed.
 */
export function ItemErrorText({ text }: { text: string | null }) {
  const [expanded, setExpanded] = useState(false);
  if (!text) return <>—</>;
  const long = text.length > ERROR_PREVIEW_CHARS;
  return (
    <span title={long ? text : undefined} data-testid="item-error">
      {long && !expanded ? `${text.slice(0, ERROR_PREVIEW_CHARS)}…` : text}
      {long && (
        <button type="button" className="ml-1 text-accent hover:underline" aria-expanded={expanded} onClick={() => setExpanded((v) => !v)}>
          {expanded ? 'Show less' : 'Show more'}
        </button>
      )}
    </span>
  );
}
