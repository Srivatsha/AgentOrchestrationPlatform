/**
 * File: ChipFilterBar.tsx
 * Added 2026-11-15 (build-connector-operations-catalog). The row of filter chips above a catalog table (Agent Hub's
 * connector operations and node types, and Workflow Studio's node reference): "All" first, then one chip per choice with
 * its count. Each chip is a toggle button with `aria-pressed`; choosing the pressed chip again goes back to "All". One
 * choice at a time. Colours come from the shared tokens (accent for the pressed chip), and the state is also the
 * `aria-pressed` attribute, never colour alone.
 */

/** One chip. */
export interface ChipOption {
  /** The value stored in the filter (never `all`, which is the reserved "All" chip). */
  readonly id: string;
  /** The visible words. */
  readonly label: string;
  /** How many items the chip would show. */
  readonly count: number;
}

/** The reserved value meaning "no category filter". */
export const ALL_CHIPS = 'all';

/**
 * The chip row.
 * @param props `label` names the group for assistive tech; `total` is the count on the All chip; `options` are the other chips; `value` is the chosen id (or `all`); `onChange` receives the new id.
 * @returns A labelled group of toggle buttons.
 * @remarks
 * Steps:
 * 1. Render "All" with the total, pressed when `value` is `all` (or names no chip).
 * 2. Render one chip per option, pressed when it equals `value`.
 * 3. Choosing a pressed option again calls `onChange('all')`.
 */
export function ChipFilterBar({ label, total, options, value, onChange }: { label: string; total: number; options: readonly ChipOption[]; value: string; onChange(id: string): void }) {
  const active = options.some((o) => o.id === value) ? value : ALL_CHIPS;
  return (
    <div role="group" aria-label={label} className="flex flex-wrap gap-2">
      <Chip label="All" count={total} pressed={active === ALL_CHIPS} onClick={() => onChange(ALL_CHIPS)} />
      {options.map((o) => (
        <Chip key={o.id} label={o.label} count={o.count} pressed={active === o.id} onClick={() => onChange(active === o.id ? ALL_CHIPS : o.id)} />
      ))}
    </div>
  );
}

/** One toggle chip: the label and a count, pressed or not. */
function Chip({ label, count, pressed, onClick }: { label: string; count: number; pressed: boolean; onClick(): void }) {
  return (
    <button
      type="button"
      aria-pressed={pressed}
      onClick={onClick}
      className={`inline-flex items-center gap-1.5 rounded-full border px-3 py-1 text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-focus ${pressed ? 'border-accent bg-accent-tint font-medium text-ink' : 'border-line bg-surface text-ink-soft hover:bg-surface-2'}`}
    >
      <span>{label}</span>
      <span className="tabular-nums text-xs text-ink-muted">{count}</span>
    </button>
  );
}
