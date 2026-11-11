/**
 * File: contrastRatio.ts
 * WCAG 2.x contrast maths for the style guide's live syntax-colour check. It reads the browser's
 * computed `rgb(...)` / `rgba(...)` colour strings, so what is measured is what is actually painted
 * in each themed region, not a copy of the token values.
 */

/**
 * Parses a computed CSS colour into 0-255 channels.
 * @param css A computed colour such as `rgb(5, 80, 174)` or `rgba(0, 0, 0, 0.5)`.
 * @returns The red, green and blue channels, or null if the string is not an rgb colour.
 */
export function parseRgb(css: string): [number, number, number] | null {
  const m = /rgba?\(\s*(\d+)[\s,]+(\d+)[\s,]+(\d+)/.exec(css);
  return m ? [Number(m[1]), Number(m[2]), Number(m[3])] : null;
}

/**
 * Relative luminance of a colour.
 * @param rgb The channels, 0-255.
 * @returns The WCAG relative luminance, 0 to 1.
 */
export function luminance([r, g, b]: readonly [number, number, number]): number {
  const lin = (v: number) => {
    const c = v / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
}

/**
 * Contrast ratio between two colours.
 * @param a One colour.
 * @param b The other colour.
 * @returns The ratio from 1 to 21 (4.5 is the AA minimum for normal text).
 */
export function contrastRatio(a: readonly [number, number, number], b: readonly [number, number, number]): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}
