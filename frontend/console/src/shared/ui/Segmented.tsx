/**
 * File: Segmented.tsx
 * Added 2026-12-03 (build-agents-as-tools 17.1b-2). A small segmented control: a row of toggle buttons where exactly one is pressed
 * (the Agent Hub kind filter, the delegation depth setting). Each segment is a button with `aria-pressed`, so the state is a
 * word for assistive technology and never colour alone. Colours come from the shared Button variants.
 */
import { Button } from './Button';

/** One segment: the value it stands for and its label. */
export interface SegmentedOption<T extends string | number> {
  value: T;
  label: string;
}

/** Props of {@link Segmented}. */
export interface SegmentedProps<T extends string | number> {
  /** The accessible name of the group. */
  label: string;
  options: readonly SegmentedOption<T>[];
  value: T;
  onChange(value: T): void;
  /** Disables every segment (for example while saving). */
  disabled?: boolean;
}

/**
 * A segmented control.
 * @param props See {@link SegmentedProps}.
 * @returns A labelled group of toggle buttons; the pressed one is the primary variant.
 * @remarks Steps: 1. One small button per option. 2. The option equal to `value` is pressed. 3. A click calls `onChange` with that option's value (also when it is already pressed, so a caller may ignore repeats).
 */
export function Segmented<T extends string | number>({ label, options, value, onChange, disabled }: SegmentedProps<T>) {
  return (
    <div role="group" aria-label={label} className="inline-flex items-center gap-1">
      {options.map((o) => (
        <Button key={String(o.value)} size="sm" variant={o.value === value ? 'primary' : 'secondary'} aria-pressed={o.value === value} disabled={disabled} onClick={() => onChange(o.value)}>
          {o.label}
        </Button>
      ))}
    </div>
  );
}
