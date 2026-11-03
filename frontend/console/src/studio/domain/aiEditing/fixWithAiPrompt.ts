// File: fixWithAiPrompt.ts
// Builds the prefilled chat message the ValidationPanel's "Fix with AI" action sends. Kept pure so
// the exact wording (which the model's reply quality depends on) is unit-tested rather than
// buried in a click handler. The message states the issue's stable code, its message and the
// node/edge it points at, then asks for the smallest fix as a workflow-operations block so the
// reply flows through the same preview-before-apply card as any other AI edit.

import type { ValidationIssue } from '../types';

/** Builds the user-visible message describing `issue` and asking the assistant to fix it. */
export function buildFixWithAiPrompt(issue: ValidationIssue): string {
  const lines = [
    `Please fix this ${issue.severity === 'blocking' ? 'blocking validation issue' : 'validation warning'} in the workflow.`,
    `Code: ${issue.code}`,
    `Message: ${issue.message}`,
  ];
  if (issue.nodeId) lines.push(`Node: ${issue.nodeId}`);
  if (issue.edgeId) lines.push(`Edge: ${issue.edgeId}`);
  lines.push('Propose the smallest change that resolves it as a workflow-operations block. If you need a value from me, ask instead of guessing.');
  return lines.join('\n');
}
