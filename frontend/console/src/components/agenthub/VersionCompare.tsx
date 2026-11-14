/**
 * File: VersionCompare.tsx
 * Added 2026-11-13 (build-library-console). The "Compare versions" block shared by the agent and tool editors:
 * two selects (From and To, newest two by default) and, below them, whatever the editor renders for that pair.
 * Also the two display parts of a comparison: `DiffText` (a line diff where added and removed lines carry a
 * + or - mark as well as a tint, so the change is never colour alone) and `FieldChangeList`.
 */
import { useId, useState, type ReactNode } from 'react';
import type { DiffLine, FieldChange } from './versionDiff';

/** One version offered in the selects. */
export interface CompareVersion {
  readonly id: string;
  readonly versionNumber: number;
  readonly status: string;
}

const LINE_CLASS: Record<DiffLine['kind'], string> = {
  same: 'text-ink-soft',
  add: 'bg-success-tint text-ink',
  del: 'bg-danger-tint text-ink',
};
const LINE_MARK: Record<DiffLine['kind'], string> = { same: ' ', add: '+', del: '-' };

/**
 * Renders a line diff.
 * @param props The diff lines and an accessible label.
 * @returns A monospace block, one row per line, with a + or - mark on changed lines.
 */
export function DiffText({ lines, label }: { lines: readonly DiffLine[]; label: string }) {
  return (
    <pre aria-label={label} className="max-h-72 overflow-auto rounded-md border border-line bg-surface p-2 font-mono text-xs">
      {lines.map((l, i) => (
        <div key={i} className={`whitespace-pre-wrap ${LINE_CLASS[l.kind]}`} data-diff={l.kind}>
          {`${LINE_MARK[l.kind]} ${l.text}`}
        </div>
      ))}
    </pre>
  );
}

/**
 * Renders the changed fields of a comparison.
 * @param props The changes.
 * @returns A table of field, old value and new value, or a sentence when nothing else changed.
 */
export function FieldChangeList({ changes }: { changes: readonly FieldChange[] }) {
  if (changes.length === 0) return <p className="text-sm text-ink-soft">No other field differs between these versions.</p>;
  return (
    <table className="data-table">
      <caption className="sr-only">Changed fields</caption>
      <thead>
        <tr>
          <th scope="col">Field</th>
          <th scope="col">From</th>
          <th scope="col">To</th>
        </tr>
      </thead>
      <tbody>
        {changes.map((c) => (
          <tr key={c.label}>
            <td>{c.label}</td>
            <td className="font-mono text-xs">{c.from}</td>
            <td className="font-mono text-xs">{c.to}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/**
 * The compare block.
 * @param props The versions (any order) and a render function for the chosen pair.
 * @returns The two selects and the rendered comparison; a hint when fewer than two versions exist.
 * @remarks
 * Steps:
 * 1. Sort versions oldest first for the selects; default From to the second newest and To to the newest.
 * 2. Re-render the comparison whenever either select changes.
 */
export function VersionCompare({ versions, children }: { versions: readonly CompareVersion[]; children(fromId: string, toId: string): ReactNode }) {
  const base = useId();
  const sorted = [...versions].sort((a, b) => a.versionNumber - b.versionNumber);
  const [from, setFrom] = useState<string | null>(null);
  const [to, setTo] = useState<string | null>(null);
  if (sorted.length < 2) return <p className="text-sm text-ink-soft">A comparison needs at least two versions.</p>;
  const fromId = from ?? sorted[sorted.length - 2].id;
  const toId = to ?? sorted[sorted.length - 1].id;
  const options = sorted.map((v) => (
    <option key={v.id} value={v.id}>{`v${v.versionNumber} (${v.status})`}</option>
  ));
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-end gap-3">
        <div>
          <label className="field-label" htmlFor={`${base}-from`}>
            Compare from
          </label>
          <select id={`${base}-from`} className="field-input" value={fromId} onChange={(e) => setFrom(e.target.value)}>
            {options}
          </select>
        </div>
        <div>
          <label className="field-label" htmlFor={`${base}-to`}>
            To
          </label>
          <select id={`${base}-to`} className="field-input" value={toId} onChange={(e) => setTo(e.target.value)}>
            {options}
          </select>
        </div>
      </div>
      {children(fromId, toId)}
    </div>
  );
}
