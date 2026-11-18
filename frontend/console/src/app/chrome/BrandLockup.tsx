/**
 * File: BrandLockup.tsx
 * The Swyft brand block: the chip mark, a thin vertical divider, the product name, and (from the
 * `md` breakpoint up) the tagline. It carries only header tokens, so it must sit on the red header
 * band (the app header and the sign-in card's band). The name is the accessible text; the mark and
 * divider are decorative. The header wraps it in its home link; the sign-in page renders it as the
 * page's `h1` brand.
 */
import type { AppInfo } from './appInfo';
import { BrandMark } from './BrandMark';

/** Props of {@link BrandLockup}. */
export interface BrandLockupProps {
  /** Product name and tagline (see `readAppInfo`). */
  info: Pick<AppInfo, 'productName' | 'tagline'>;
  /** When set, the name renders as a heading of this level (the sign-in page uses 1); otherwise a plain span. */
  headingLevel?: 1 | 2;
}

/**
 * Renders the lockup.
 * @param props See {@link BrandLockupProps}.
 * @remarks
 * Steps: mark, divider, name (heading or span), then the tagline hidden below `md`.
 */
export function BrandLockup({ info, headingLevel }: BrandLockupProps) {
  const nameClass = 'font-display text-brand font-bold leading-none text-header-ink';
  return (
    <span className="flex items-center gap-3">
      <BrandMark size={28} />
      <span className="h-6 w-px flex-none bg-header-divider" aria-hidden="true" />
      {headingLevel === 1 ? <h1 className={nameClass}>{info.productName}</h1> : <span className={nameClass}>{info.productName}</span>}
      <span className="hidden text-sm font-normal text-header-ink md:inline">{info.tagline}</span>
    </span>
  );
}
