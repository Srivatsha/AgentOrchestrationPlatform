/**
 * File: contrastRatio.test.ts
 * Tests the WCAG contrast maths used by the style guide's live syntax-colour check against known values.
 */
import { describe, expect, it } from 'vitest';
import { contrastRatio, parseRgb } from './contrastRatio';

describe('contrastRatio', () => {
  it('gives 21:1 for black on white and 1:1 for identical colours', () => {
    expect(contrastRatio([0, 0, 0], [255, 255, 255])).toBeCloseTo(21, 5);
    expect(contrastRatio([10, 20, 30], [10, 20, 30])).toBeCloseTo(1, 5);
  });

  it('parses computed rgb and rgba strings', () => {
    expect(parseRgb('rgb(5, 80, 174)')).toEqual([5, 80, 174]);
    expect(parseRgb('rgba(0, 0, 0, 0.5)')).toEqual([0, 0, 0]);
    expect(parseRgb('transparent')).toBeNull();
  });

  it('reproduces the measured ratio of the light-theme key colour on white', () => {
    expect(contrastRatio([0x05, 0x50, 0xae], [255, 255, 255])).toBeCloseTo(7.59, 2);
  });
});
