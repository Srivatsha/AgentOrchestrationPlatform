// File: decimal.ts
// Exact decimal arithmetic for the Calculate engine, on {mantissa BigInt, scale} pairs (TypeScript port of DecimalMath.cs). Nothing goes through a float, so
// money never drifts and "0.1 + 0.2" is exactly 0.3. A number is held normalized (no trailing fractional zeros, zero is 0 at scale 0) and only when it fits
// the engine range: at most 28 significant digits and at most 28 decimals. Anything else is refused (null / Overflow), never silently rounded. Division is the
// one inexact operation: it rounds half away from zero to 10 decimals. round() also rounds half away from zero.

import { LIMITS } from './errors';

/** An exact decimal: value = mantissa / 10^scale, normalized (see file header). */
export interface Dec {
  readonly m: bigint;
  readonly s: number;
}

const TEN = 10n;
const LIMIT = TEN ** BigInt(LIMITS.maxNumberDigits);

/** 10^n as a BigInt. */
function pow10(n: number): bigint {
  return TEN ** BigInt(n);
}

/** Absolute value of a BigInt. */
function babs(x: bigint): bigint {
  return x < 0n ? -x : x;
}

/**
 * Removes trailing fractional zeros (zero becomes 0 at scale 0).
 * @param m The mantissa.
 * @param s The scale.
 * @returns The normalized pair.
 */
function strip(m: bigint, s: number): Dec {
  if (m === 0n) return { m: 0n, s: 0 };
  while (s > 0 && m % TEN === 0n) {
    m /= TEN;
    s--;
  }
  return { m, s };
}

/**
 * Builds a number when it is within the engine range.
 * @param m The signed mantissa.
 * @param s The digits after the point (0 or more).
 * @returns The normalized number, or null when it has more than 28 significant digits or a scale above 28.
 */
export function makeDec(m: bigint, s: number): Dec | null {
  const n = strip(m, s);
  if (babs(n.m) >= LIMIT || n.s > LIMITS.maxNumberDigits) return null;
  return n;
}

/** The number zero. */
export const ZERO: Dec = { m: 0n, s: 0 };

/** A whole number as a Dec (the caller guarantees it is in range, such as a row count). */
export function decFromInt(n: number): Dec {
  return { m: BigInt(n), s: 0 };
}

/**
 * Parses a number literal or a JSON number's text into a normalized number.
 * @param text The text, such as 12, 0.10, -3.5 or 1E3.
 * @param allowSignAndExponent True for JSON numbers; false for grammar literals (digits and one optional fraction only).
 * @returns The number, or null when the text is not a number in range.
 * @remarks Steps: split sign, integer digits, fraction digits and exponent by hand; build mantissa and scale; apply the exponent (up to 60 up, scale up to 400 down); refuse out-of-range results.
 */
export function parseDec(text: string, allowSignAndExponent: boolean): Dec | null {
  let i = 0;
  let negative = false;
  if (allowSignAndExponent && text[i] === '-') {
    negative = true;
    i++;
  }
  let digits = '';
  let scale = 0;
  let intDigits = 0;
  const isD = (c: string | undefined): boolean => c !== undefined && c >= '0' && c <= '9';
  while (i < text.length && isD(text[i])) {
    digits += text[i++];
    intDigits++;
  }
  if (intDigits === 0) return null;
  if (text[i] === '.') {
    i++;
    let fractionDigits = 0;
    while (i < text.length && isD(text[i])) {
      digits += text[i++];
      fractionDigits++;
    }
    if (fractionDigits === 0) return null;
    scale = fractionDigits;
  }
  let exponent = 0;
  if (i < text.length && allowSignAndExponent && (text[i] === 'e' || text[i] === 'E')) {
    i++;
    let expNegative = false;
    if (text[i] === '+' || text[i] === '-') {
      expNegative = text[i] === '-';
      i++;
    }
    let expDigits = 0;
    while (i < text.length && isD(text[i]) && expDigits < 5) {
      exponent = exponent * 10 + (text.charCodeAt(i++) - 48);
      expDigits++;
    }
    if (expDigits === 0) return null;
    if (expNegative) exponent = -exponent;
  }
  if (i !== text.length) return null;
  let mantissa = BigInt(digits);
  if (negative) mantissa = -mantissa;
  if (exponent > 0) {
    if (exponent > 60) return null;
    const shifted = scale - exponent;
    if (shifted >= 0) scale = shifted;
    else {
      mantissa *= pow10(-shifted);
      scale = 0;
    }
  } else if (exponent < 0) {
    scale += -exponent;
    if (scale > 400) return null;
  }
  return makeDec(mantissa, scale);
}

/** Adds or subtracts exactly; null on Overflow. */
function combine(a: Dec, b: Dec, subtract: boolean): Dec | null {
  const scale = Math.max(a.s, b.s);
  const left = a.m * pow10(scale - a.s);
  const right = b.m * pow10(scale - b.s);
  return makeDec(subtract ? left - right : left + right, scale);
}

/** Adds two numbers exactly; null on Overflow. */
export function addDec(a: Dec, b: Dec): Dec | null {
  return combine(a, b, false);
}

/** Subtracts b from a exactly; null on Overflow. */
export function subDec(a: Dec, b: Dec): Dec | null {
  return combine(a, b, true);
}

/** Multiplies two numbers exactly; null on Overflow. */
export function mulDec(a: Dec, b: Dec): Dec | null {
  return makeDec(a.m * b.m, a.s + b.s);
}

/**
 * Divides a by b, rounding half away from zero to 10 decimal places.
 * @param a The dividend.
 * @param b The divisor (not zero; the caller reports DivisionByZero).
 * @returns The quotient, or null on Overflow.
 * @remarks Steps: the exact quotient is (ma * 10^sb) / (mb * 10^sa); scale by 10^10, divide magnitudes with remainder, add one when twice the remainder reaches the divisor, apply the sign.
 */
export function divDec(a: Dec, b: Dec): Dec | null {
  const numerator = babs(a.m) * pow10(b.s) * pow10(LIMITS.divisionScale);
  const denominator = babs(b.m) * pow10(a.s);
  let quotient = numerator / denominator;
  const remainder = numerator % denominator;
  if (remainder * 2n >= denominator) quotient += 1n;
  if (sign(a) * sign(b) < 0) quotient = -quotient;
  return makeDec(quotient, LIMITS.divisionScale);
}

/** Rounds to a number of decimal places (0 or more), half away from zero. */
export function roundDec(value: Dec, digits: number): Dec {
  if (value.s <= digits) return value;
  const divisor = pow10(value.s - digits);
  const mag = babs(value.m);
  let quotient = mag / divisor;
  const remainder = mag % divisor;
  if (remainder * 2n >= divisor) quotient += 1n;
  if (value.m < 0n) quotient = -quotient;
  return makeDec(quotient, digits) ?? value;
}

/** The sign of a number: -1, 0 or 1. */
export function sign(a: Dec): number {
  return a.m < 0n ? -1 : a.m > 0n ? 1 : 0;
}

/** Negates a number (always in range when the input is). */
export function negDec(a: Dec): Dec {
  return { m: -a.m, s: a.s };
}

/** Absolute value. */
export function absDec(a: Dec): Dec {
  return a.m < 0n ? { m: -a.m, s: a.s } : a;
}

/** Compares two numbers numerically: -1, 0 or 1. */
export function cmpDec(a: Dec, b: Dec): number {
  const scale = Math.max(a.s, b.s);
  const l = a.m * pow10(scale - a.s);
  const r = b.m * pow10(scale - b.s);
  return l < r ? -1 : l > r ? 1 : 0;
}

/**
 * The canonical text of a number: plain digits, optional leading minus, a point only when there is a fraction, no trailing zeros, zero as 0.
 * @param v The number.
 * @returns The canonical text (a string, so it never goes through a float).
 */
export function decToString(v: Dec): string {
  let digits = babs(v.m).toString();
  if (v.s > 0) {
    digits = digits.padStart(v.s + 1, '0');
    digits = digits.slice(0, digits.length - v.s) + '.' + digits.slice(digits.length - v.s);
  }
  return v.m < 0n ? '-' + digits : digits;
}
