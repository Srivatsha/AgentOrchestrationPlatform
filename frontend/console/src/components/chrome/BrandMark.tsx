/**
 * File: BrandMark.tsx
 * The Swyft chip mark: a rounded square with two pins on each side and a small branching path inside,
 * drawn as an inline SVG in the header-mark token colour (gold). Decorative: it is `aria-hidden`, so the
 * product name beside it is the accessible text. Used by the header and the sign-in page.
 */

/** Props of {@link BrandMark}. */
export interface BrandMarkProps {
  /** Pixel size of the (square) mark; defaults to 24. */
  size?: number;
  /** Extra classes (the colour comes from `text-header-mark` unless overridden). */
  className?: string;
}

/**
 * Renders the chip mark.
 * @param props See {@link BrandMarkProps}.
 * @remarks
 * Steps: draw the chip body, then the pins, then the inner path, all as strokes in `currentColor`
 * (no fill), so the colour is controlled by one text-colour class from the design tokens.
 */
export function BrandMark({ size = 24, className = 'text-header-mark' }: BrandMarkProps) {
  return (
    <svg
      xmlns="http://www.w3.org/2000/svg"
      viewBox="0 0 24 24"
      width={size}
      height={size}
      fill="none"
      stroke="currentColor"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
      className={`flex-none ${className}`}
    >
      <rect x="6.5" y="6.5" width="11" height="11" rx="2" strokeWidth="2" />
      <path d="M9.5 3v3.5M14.5 3v3.5M9.5 17.5V21M14.5 17.5V21M3 9.5h3.5M3 14.5h3.5M17.5 9.5H21M17.5 14.5H21" strokeWidth="1.8" />
      <path d="M10 14.5V12l2-2 2 2v2.5" strokeWidth="1.6" />
    </svg>
  );
}
