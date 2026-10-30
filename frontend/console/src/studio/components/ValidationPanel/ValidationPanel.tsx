// File: ValidationPanel.tsx
// Renders every ValidationIssue the real GraphValidator returns - blocking issues (which disable
// Publish, per StudioToolbar.tsx) and warnings (which never do) are visually and semantically
// distinct, using the shared danger/warning tokens (never the brand accent, per tokens.css's own
// README: "success/danger/warning... must never be reused for decoration"). The panel is an
// aria-live region so a validation change (e.g. after an edit) is announced to a screen reader
// without the user needing to re-focus it - this chunk's own accessibility bar.

import type { ValidationIssue } from '../../domain/types';

/** Props for the panel. */
export interface ValidationPanelProps {
  readonly issues: readonly ValidationIssue[];
  readonly onIssueClick?: (issue: ValidationIssue) => void;
}

/**
 * Renders the blocking/warning issue lists.
 *
 * Steps:
 * 1. Partition issues by severity.
 * 2. Render a clear "zero blocking issues" success state when there are none - the absence of a
 *    list is not itself legible AX, an explicit positive statement is.
 * 3. Each issue is a real button (not just styled text) when `onIssueClick` is supplied, so
 *    clicking a finding can select the offending node/edge on the canvas.
 */
export function ValidationPanel({ issues, onIssueClick }: ValidationPanelProps) {
  const blocking = issues.filter((i) => i.severity === 'blocking');
  const warnings = issues.filter((i) => i.severity === 'warning');

  return (
    <div className="flex flex-col gap-3 p-3" aria-live="polite" data-testid="validation-panel">
      <h2 className="text-xs uppercase tracking-wide text-ink-soft font-semibold">Validation</h2>

      {blocking.length === 0 ? (
        <p className="text-sm text-success" data-testid="validation-zero-blocking">
          No blocking issues — ready to publish.
        </p>
      ) : (
        <ul className="flex flex-col gap-1">
          {blocking.map((issue, i) => (
            <li key={`${issue.code}-${i}`}>
              <IssueRow issue={issue} tone="danger" onClick={onIssueClick} />
            </li>
          ))}
        </ul>
      )}

      {warnings.length > 0 && (
        <ul className="flex flex-col gap-1">
          {warnings.map((issue, i) => (
            <li key={`${issue.code}-${i}`}>
              <IssueRow issue={issue} tone="warning" onClick={onIssueClick} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/** One issue row, colored by its tone (danger for blocking, warning for warning). */
function IssueRow({ issue, tone, onClick }: { issue: ValidationIssue; tone: 'danger' | 'warning'; onClick?: (issue: ValidationIssue) => void }) {
  const toneClass = tone === 'danger' ? 'bg-danger-tint text-danger' : 'bg-warning-tint text-warning';
  return (
    <button
      type="button"
      onClick={() => onClick?.(issue)}
      className={`w-full text-left text-xs px-2 py-1 rounded-sm ${toneClass}`}
      data-testid={`validation-issue-${issue.code}`}
    >
      <span className="font-mono">[{issue.code}]</span> {issue.message}
    </button>
  );
}
