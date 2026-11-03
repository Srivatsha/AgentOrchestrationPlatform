// File: ValidationPanel.tsx
// Renders every ValidationIssue the real GraphValidator returns - blocking issues (which disable
// Publish, per StudioToolbar.tsx) and warnings (which never do) are visually and semantically
// distinct, using the shared danger/warning tokens (never the brand accent, per tokens.css's own
// README: "success/danger/warning... must never be reused for decoration"). The panel is an
// aria-live region so a validation change (e.g. after an edit) is announced to a screen reader
// without the user needing to re-focus it - this chunk's own accessibility bar.

import { IconSparkles } from '../../../components/icons';
import { requestAiPrompt } from '../../domain/aiEditing/aiPromptBus';
import { buildFixWithAiPrompt } from '../../domain/aiEditing/fixWithAiPrompt';
import type { ValidationIssue } from '../../domain/types';

/** Props for the panel. */
export interface ValidationPanelProps {
  readonly issues: readonly ValidationIssue[];
  readonly onIssueClick?: (issue: ValidationIssue) => void;
  /**
   * Called when the author clicks "Fix with AI" on a row. Defaults to sending a prefilled message
   * describing the issue (code, message, node/edge) to the AI chat panel, whose reply then goes
   * through the normal preview-before-apply card.
   */
  readonly onFixWithAi?: (issue: ValidationIssue) => void;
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
export function ValidationPanel({ issues, onIssueClick, onFixWithAi = (issue) => requestAiPrompt(buildFixWithAiPrompt(issue)) }: ValidationPanelProps) {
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
              <IssueRow issue={issue} tone="danger" onClick={onIssueClick} onFix={onFixWithAi} />
            </li>
          ))}
        </ul>
      )}

      {warnings.length > 0 && (
        <ul className="flex flex-col gap-1">
          {warnings.map((issue, i) => (
            <li key={`${issue.code}-${i}`}>
              <IssueRow issue={issue} tone="warning" onClick={onIssueClick} onFix={onFixWithAi} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/**
 * One issue row, colored by its tone (danger for blocking, warning for warning). The row is a
 * flex container holding two sibling buttons (select-on-canvas, Fix with AI) - never one button
 * nested in another, which is invalid HTML and breaks keyboard/AT behaviour.
 */
function IssueRow({
  issue,
  tone,
  onClick,
  onFix,
}: {
  issue: ValidationIssue;
  tone: 'danger' | 'warning';
  onClick?: (issue: ValidationIssue) => void;
  onFix: (issue: ValidationIssue) => void;
}) {
  const toneClass = tone === 'danger' ? 'bg-danger-tint text-danger' : 'bg-warning-tint text-warning';
  return (
    <div className={`flex items-start gap-1 rounded-sm ${toneClass}`}>
      <button
        type="button"
        onClick={() => onClick?.(issue)}
        className="min-w-0 flex-1 text-left text-xs px-2 py-1 rounded-sm"
        data-testid={`validation-issue-${issue.code}`}
      >
        <span className="font-mono">[{issue.code}]</span> {issue.message}
      </button>
      <button
        type="button"
        onClick={() => onFix(issue)}
        className="flex flex-shrink-0 items-center gap-1 px-2 py-1 text-xs font-medium rounded-sm hover:bg-surface-2"
        aria-label={`Fix ${issue.code} with AI`}
        data-testid={`validation-fix-${issue.code}`}
      >
        <IconSparkles size={12} />
        Fix with AI
      </button>
    </div>
  );
}
