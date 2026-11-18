/**
 * File: versionDiff.ts
 * Added 2026-11-13 (build-library-console). Pure helpers that compare two versions of an agent or a tool for the
 * Agent Hub's "Compare versions" view: a line diff for long text (agent instructions, JSON schemas) and a field
 * diff for everything else. No React and no I/O, so both are unit tested directly. Nothing here sees a secret:
 * the inputs are version definitions, which hold credential names only.
 */
import type { AgentVersionDefinition } from '@/shared/api/IAgentCatalogClient';
import type { ToolVersionDefinition } from '@/shared/api/IToolCatalogClient';

/** One line of a text diff: unchanged, only in the newer text (add), or only in the older text (del). */
export interface DiffLine {
  readonly kind: 'same' | 'add' | 'del';
  readonly text: string;
}

/** One changed field of a version, shown as "label: from -> to". */
export interface FieldChange {
  readonly label: string;
  readonly from: string;
  readonly to: string;
}

/**
 * Diffs two texts line by line.
 * @param before The older text.
 * @param after The newer text.
 * @returns Every line of both texts in reading order, each marked same, add or del.
 * @remarks
 * Steps:
 * 1. Split both texts into lines.
 * 2. Build the longest-common-subsequence table (texts here are short: instructions and schemas).
 * 3. Walk the table from the top, emitting a shared line as `same`, and otherwise the line that keeps the longer common tail, as `del` (older) or `add` (newer).
 */
export function diffLines(before: string, after: string): DiffLine[] {
  const a = before.split('\n');
  const b = after.split('\n');
  const lcs: number[][] = Array.from({ length: a.length + 1 }, () => new Array<number>(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      lcs[i][j] = a[i] === b[j] ? lcs[i + 1][j + 1] + 1 : Math.max(lcs[i + 1][j], lcs[i][j + 1]);
    }
  }
  const out: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < a.length && j < b.length) {
    if (a[i] === b[j]) {
      out.push({ kind: 'same', text: a[i] });
      i++;
      j++;
    } else if (lcs[i + 1][j] >= lcs[i][j + 1]) {
      out.push({ kind: 'del', text: a[i++] });
    } else {
      out.push({ kind: 'add', text: b[j++] });
    }
  }
  while (i < a.length) out.push({ kind: 'del', text: a[i++] });
  while (j < b.length) out.push({ kind: 'add', text: b[j++] });
  return out;
}

/**
 * Lists the fields that differ between two agent versions, other than the instructions (those get a line diff).
 * @param from The older version.
 * @param to The newer version.
 * @param toolLabel Turns a tool version id into a readable label (name and version); unknown ids may return the id.
 * @returns One change per differing field, in a stable order; empty when only the instructions differ or nothing does.
 * @remarks
 * Steps:
 * 1. Compare model alias, both loop limits and both tool-call caps as plain values.
 * 2. Compare the tool allow-lists as sets and report what was added and what was removed.
 */
export function agentFieldChanges(from: AgentVersionDefinition, to: AgentVersionDefinition, toolLabel: (toolVersionId: string) => string): FieldChange[] {
  const changes: FieldChange[] = [];
  const push = (label: string, a: string | number | null, b: string | number | null) => {
    if (a !== b) changes.push({ label, from: a === null ? '(default)' : String(a), to: b === null ? '(default)' : String(b) });
  };
  push('Model alias', from.modelAlias, to.modelAlias);
  push('Max iterations', from.maxIterations, to.maxIterations);
  push('Max context tokens', from.maxContextTokens, to.maxContextTokens);
  push('Tool calls per response', from.maxToolCallsPerResponse, to.maxToolCallsPerResponse);
  push('Tool calls per run step', from.maxToolCallsPerNode, to.maxToolCallsPerNode);
  const before = new Set(from.toolVersionIds.map((id) => id.toLowerCase()));
  const after = new Set(to.toolVersionIds.map((id) => id.toLowerCase()));
  const added = to.toolVersionIds.filter((id) => !before.has(id.toLowerCase())).map(toolLabel);
  const removed = from.toolVersionIds.filter((id) => !after.has(id.toLowerCase())).map(toolLabel);
  if (added.length > 0 || removed.length > 0) {
    changes.push({
      label: 'Tools',
      from: removed.length > 0 ? `removed ${removed.join(', ')}` : '(none removed)',
      to: added.length > 0 ? `added ${added.join(', ')}` : '(none added)',
    });
  }
  return changes;
}

/**
 * Lists the fields that differ between two tool versions, other than the input schema (that gets a line diff).
 * @param from The older version.
 * @param to The newer version.
 * @returns One change per differing field: connector, side effect, operation settings and the credential pointer names.
 * @remarks Steps: compare each field as text; a missing credential name reads as "(none)".
 */
export function toolFieldChanges(from: ToolVersionDefinition, to: ToolVersionDefinition): FieldChange[] {
  const changes: FieldChange[] = [];
  const push = (label: string, a: string | null, b: string | null) => {
    if (a !== b) changes.push({ label, from: a ?? '(none)', to: b ?? '(none)' });
  };
  push('Connector', from.connectorType, to.connectorType);
  push('Changes data', from.sideEffect === 'Write' ? 'Yes' : 'No', to.sideEffect === 'Write' ? 'Yes' : 'No');
  push('Operation settings', from.operationConfigJson, to.operationConfigJson);
  push('Credential target type', from.credentialTargetType, to.credentialTargetType);
  push('Credential scope name', from.credentialScopeName, to.credentialScopeName);
  return changes;
}
