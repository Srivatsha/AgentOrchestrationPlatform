// File: calculateSecurity.test.ts
// Security-review tests for the TypeScript Calculate engine (the Studio live check runs on every keystroke, so no input may freeze the tab): whitespace and long-text inputs are
// linear (no regular expression that backtracks), the JSON bridge applies the same number rules and the 400-character cap as the engine, lone surrogates are refused, and the
// work budget stops a runaway calculation. Time limits are deliberately generous (a quadratic version takes many seconds) so the tests are stable on a slow machine.

import { describe, expect, it } from 'vitest';
import { parseDec } from './decimal';
import { evaluateExpressions, parseExpressions } from './engine';
import { hasLoneSurrogate, jsonTextToBinding, parseExactJson, parseSampleValue, toBindingValue } from './exactJson';
import { lineSegments } from './highlight';
import { numV, textV, type BindingValue } from './values';

/** Runs a function and returns how long it took in milliseconds. */
function timed(run: () => void): number {
  const start = performance.now();
  run();
  return performance.now() - start;
}

describe('whitespace and long input are linear', () => {
  const spaces = ' '.repeat(200_000);

  it('validates a line padded with 200,000 spaces inside, before and after in well under a second', () => {
    for (const line of [`x =${spaces}1`, `${spaces}x = 1`, `x = 1${spaces}`, `x${spaces}= 1`, `${spaces}x`, `x = 1\t${'\t '.repeat(100_000)}+ 1`]) {
      const ms = timed(() => parseExpressions([line]));
      expect(ms).toBeLessThan(1000);
    }
    expect(parseExpressions([`x =${spaces}1`]).isValid).toBe(true);
  });

  it('fails a 1 MB whitespace-padded expression fast, and reads the short padded one fast', () => {
    const megabyte = ' '.repeat(1_000_000);
    const tooLong = `x =${megabyte}${'1+'.repeat(1000)}1${megabyte}`;
    let tooLongResult = parseExpressions([tooLong]);
    expect(timed(() => { tooLongResult = parseExpressions([tooLong]); })).toBeLessThan(1000);
    expect(tooLongResult.firstError?.code).toBe('ExpressionTooLong');
    const padded = `x =${megabyte}1 + 1${megabyte}`;
    expect(timed(() => parseExpressions([padded]))).toBeLessThan(1000);
    expect(evaluateExpressions(padded, new Map()).succeeded).toBe(true);
  });

  it('evaluates long text holding a long run of spaces fast (Trim, ToUpper, join, compare)', () => {
    const text = `a${' '.repeat(30_000)}b${' '.repeat(30_000)}`;
    const bindings = new Map<string, BindingValue>([['t', { value: textV(text) }]]);
    let result = evaluateExpressions('x = {{t}}.Trim().ToUpper()\ny = join({{t}}, "z")\nz = {{t}} == {{t}}', bindings);
    expect(timed(() => { result = evaluateExpressions('x = {{t}}.Trim().ToUpper()\ny = join({{t}}, "z")\nz = {{t}} == {{t}}', bindings); })).toBeLessThan(1000);
    expect(result.succeeded).toBe(true);
    expect(result.values[0]!.value).toEqual(textV(`A${' '.repeat(30_000)}B`));
  });

  it('colours a very long line of unfinished braces and quotes fast and keeps every character', () => {
    for (const line of ['{'.repeat(200_000), '{{'.repeat(100_000), '"'.repeat(5000) + '\\'.repeat(200_000), 'x = ' + 'a'.repeat(200_000)]) {
      let segments = lineSegments(line, 5);
      expect(timed(() => { segments = lineSegments(line, 5); })).toBeLessThan(1000);
      expect(segments.map((s) => s.text).join('')).toBe(line);
    }
  });
});

describe('number text rules (grammar literals and JSON numbers)', () => {
  it('applies the 400-character cap', () => {
    expect(parseDec('1.' + '0'.repeat(398), true)).toEqual({ m: 1n, s: 0 });
    expect(parseDec('1.' + '0'.repeat(399), true)).toBeNull();
    expect(parseDec('1.' + '0'.repeat(398), false)).toEqual({ m: 1n, s: 0 });
    expect(parseDec('1.' + '0'.repeat(399), false)).toBeNull();
    expect(parseDec('0.' + '0'.repeat(398), true)).toEqual({ m: 0n, s: 0 });
  });

  it('applies exponent, scale and digit limits', () => {
    expect(parseDec('1E61', true)).toBeNull();
    expect(parseDec('0E61', true)).toBeNull();
    expect(parseDec('1E60', true)).toBeNull(); // 61 significant digits
    expect(parseDec('1.5E-30', true)).toBeNull();
    expect(parseDec('1E-500', true)).toBeNull();
    expect(parseDec('0E-500', true)).toBeNull();
    expect(parseDec('1E123456', true)).toBeNull();
    expect(parseDec('10000000000000000000000000000E-1', true)).toEqual({ m: 10n ** 27n, s: 0 });
    expect(parseDec('1.5E1', true)).toEqual({ m: 15n, s: 0 });
    expect(parseDec('-0.0', true)).toEqual({ m: 0n, s: 0 });
    expect(parseDec('12345678901234567890123456789', true)).toBeNull();
    expect(parseDec('-1', false)).toBeNull();
    expect(parseDec('1E3', false)).toBeNull();
  });

  it('refuses a 250,000-digit number quickly through parseDec, exactJson and the sample-value path', () => {
    const digits = '1'.repeat(250_000);
    const zeros = '1.' + '0'.repeat(250_000);
    expect(timed(() => parseDec(digits, true))).toBeLessThan(100);
    expect(timed(() => parseDec(zeros, true))).toBeLessThan(100);
    const exponent = '1.' + '0'.repeat(100_000) + 'E-50000';
    for (const text of [digits, zeros, '0.' + '0'.repeat(100_000) + '1', exponent]) {
      let viaJson: BindingValue = { errorCode: '' };
      const jsonMs = timed(() => { viaJson = jsonTextToBinding(text); });
      expect(viaJson).toEqual({ errorCode: 'NumberOutOfRange' });
      expect(jsonMs).toBeLessThan(500);
      if (text === exponent) continue; // the sample box reads only plain decimals as numbers; anything else is text
      let viaSample: BindingValue | null = null;
      const sampleMs = timed(() => { viaSample = parseSampleValue(text); });
      expect(viaSample).toEqual({ errorCode: 'NumberOutOfRange' });
      expect(sampleMs).toBeLessThan(500);
    }
    const inList = parseExactJson(`[{"a":${digits}}]`)!;
    expect(toBindingValue(inList)).toEqual({ errorCode: 'NumberOutOfRange' });
  });

  it('agrees with the server on the JSON number cases of the shared vectors', () => {
    expect(jsonTextToBinding('1E61')).toEqual({ errorCode: 'NumberOutOfRange' });
    expect(jsonTextToBinding('0E61')).toEqual({ errorCode: 'NumberOutOfRange' });
    expect(jsonTextToBinding('1E99999')).toEqual({ errorCode: 'NumberOutOfRange' });
    expect(jsonTextToBinding('1E-99999')).toEqual({ errorCode: 'NumberOutOfRange' });
    expect(jsonTextToBinding('0E-500')).toEqual({ errorCode: 'NumberOutOfRange' });
    expect(jsonTextToBinding('007')).toEqual({ errorCode: 'TypeMismatch' });
    expect(jsonTextToBinding('1.')).toEqual({ errorCode: 'TypeMismatch' });
    expect(jsonTextToBinding('1.5E1')).toEqual({ value: numV({ m: 15n, s: 0 }) });
    expect(jsonTextToBinding('-0.0')).toEqual({ value: numV({ m: 0n, s: 0 }) });
    expect(jsonTextToBinding('1.' + '0'.repeat(398))).toEqual({ value: numV({ m: 1n, s: 0 }) });
    expect(jsonTextToBinding('1.' + '0'.repeat(399))).toEqual({ errorCode: 'NumberOutOfRange' });
  });
});

describe('lone surrogates', () => {
  it('detects only unpaired surrogates', () => {
    expect(hasLoneSurrogate('\ud800')).toBe(true);
    expect(hasLoneSurrogate('a\udc00b')).toBe(true);
    expect(hasLoneSurrogate('\ud800a')).toBe(true);
    expect(hasLoneSurrogate('\ude00\ud83d')).toBe(true);
    expect(hasLoneSurrogate('😀')).toBe(false);
    expect(hasLoneSurrogate('plain')).toBe(false);
  });

  it('gives InvalidText for a JSON string or property name with a lone surrogate, and keeps a valid pair', () => {
    expect(jsonTextToBinding('"\\ud800"')).toEqual({ errorCode: 'InvalidText' });
    expect(jsonTextToBinding('[{"a":"\\udc00x"}]')).toEqual({ errorCode: 'InvalidText' });
    expect(jsonTextToBinding('[{"\\ud800":1}]')).toEqual({ errorCode: 'InvalidText' });
    expect(jsonTextToBinding('"\\ud83d\\ude00"')).toEqual({ value: textV('😀') });
  });

  it('refuses a lone surrogate inside a text literal at its column', () => {
    const result = evaluateExpressions('x = "ab\ud800"', new Map());
    expect(result.failure?.code).toBe('InvalidCharacter');
    expect(result.failure?.message).toBe("Line 1: character 'U+D800' is not allowed inside text.");
    expect(result.failure?.column).toBe(8);
    expect(evaluateExpressions('x = "😀"', new Map()).succeeded).toBe(true);
  });
});

describe('work budget', () => {
  it('stops a runaway calculation with TooMuchWork and the documented message', () => {
    const rows = Array.from({ length: 10_000 }, () => new Map([['A', numV({ m: 1n, s: 0 })]]));
    const bindings = new Map<string, BindingValue>([['l', { value: { t: 'list', rows } }]]);
    const term = Array.from({ length: 60 }, () => '{{l}}.Sum(r => r.A * 2)').join(' + ');
    const line = ['a', 'b', 'c', 'd'].map((n) => `${n} = ${term}`).join('\n');
    let result = evaluateExpressions(line, bindings);
    const ms = timed(() => { result = evaluateExpressions(line, bindings); });
    expect(result.failure?.code).toBe('TooMuchWork');
    expect(result.failure?.message).toMatch(/^Line [2-4]: the calculation would do more than 5000000 units of work.$/);
    expect(ms).toBeLessThan(5000);
  });
});
