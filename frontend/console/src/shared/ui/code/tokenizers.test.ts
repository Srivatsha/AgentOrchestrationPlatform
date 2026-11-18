/**
 * File: tokenizers.test.ts
 * Tests the JSON tokenizer, the whitespace-only re-indenter, the fold finder and the on-demand
 * language modules: every token kind, lossless round trips, and no change to numbers, key order or strings.
 */
import { describe, expect, it } from 'vitest';
import { computeFolds } from './computeFolds';
import { getLoadedTokenizer, loadLanguage } from './loadLanguage';
import { reindentJson, tokenizeJson } from './tokenizeJson';
import { splitTokensIntoLines } from './tokens';

const join = (tokens: { text: string }[]) => tokens.map((t) => t.text).join('');

describe('tokenizeJson', () => {
  it('classifies key, string, number, boolean, null and punctuation', () => {
    const tokens = tokenizeJson('{"a": "x", "n": -1.5e3, "t": true, "z": null}');
    const kinds = (kind: string) => tokens.filter((t) => t.kind === kind).map((t) => t.text);
    expect(kinds('key')).toEqual(['"a"', '"n"', '"t"', '"z"']);
    expect(kinds('string')).toEqual(['"x"']);
    expect(kinds('number')).toEqual(['-1.5e3']);
    expect(kinds('boolean')).toEqual(['true']);
    expect(kinds('null')).toEqual(['null']);
    expect(kinds('punct')).toEqual(['{', ':', ',', ':', ',', ':', ',', ':', '}']);
  });

  it('is lossless for valid, truncated and broken input', () => {
    for (const text of ['{"a":[1,2,{"b":"c\\"d"}]}', '{"a": "unterminated', 'not json at all {', '', '  \n  ']) {
      expect(join(tokenizeJson(text))).toBe(text);
    }
  });
});

describe('reindentJson', () => {
  it('changes only whitespace: numbers, key order, duplicate keys and string contents are kept', () => {
    const source = '{"b":12345678901234567890,"a":"x  y","a":1.50,"e":[],"o":{}}';
    const out = reindentJson(source);
    expect(out).toBe('{\n  "b": 12345678901234567890,\n  "a": "x  y",\n  "a": 1.50,\n  "e": [],\n  "o": {}\n}');
    expect(out.replace(/\s+/g, '')).toBe(source.replace(/\s+/g, ''));
  });

  it('matches JSON.stringify for ordinary documents', () => {
    const value = { startNodeId: 'a', nodes: [{ id: 1, tags: ['x', 'y'], none: null }], edges: [] };
    expect(reindentJson(JSON.stringify(value))).toBe(JSON.stringify(value, null, 2));
  });
});

describe('computeFolds', () => {
  it('pairs an opener that ends its line with the closer line, ignoring one-line containers', () => {
    const lines = splitTokensIntoLines(tokenizeJson(reindentJson('{"a":[1,2],"b":{"c":[]}}')));
    const folds = computeFolds(lines);
    expect(folds.get(0)).toBe(lines.length - 1);
    expect(folds.get(1)).toBe(4);
    expect([...folds.keys()].sort((a, b) => a - b)).toEqual([0, 1, 5]);
  });
});

describe('on-demand languages', () => {
  it('are not loaded until requested, then colour and stay lossless', async () => {
    expect(getLoadedTokenizer('sql')).toBeUndefined();
    const sql = await loadLanguage('sql');
    expect(getLoadedTokenizer('sql')).toBe(sql);
    const text = "SELECT id, 'a''b' FROM t WHERE n = 3 -- note\n";
    const tokens = sql(text);
    expect(join(tokens)).toBe(text);
    expect(tokens.find((t) => t.text === 'SELECT')?.kind).toBe('keyword');
    expect(tokens.find((t) => t.text === "'a''b'")?.kind).toBe('string');
    expect(tokens.find((t) => t.text === '3')?.kind).toBe('number');
    expect(tokens.find((t) => t.text.startsWith('--'))?.kind).toBe('comment');
  });

  it('colours expressions: bindings as keywords, name heads as keys, # lines as comments', async () => {
    const expr = await loadLanguage('expression');
    const text = '# set the total\ntotal = {{nodes.a.output.n}} + 1\n';
    const tokens = expr(text);
    expect(join(tokens)).toBe(text);
    expect(tokens[0].kind).toBe('comment');
    expect(tokens.find((t) => t.text === '{{nodes.a.output.n}}')?.kind).toBe('keyword');
    expect(tokens.find((t) => t.text.trim() === 'total')?.kind).toBe('key');
  });

  it('colours JavaScript and C# keywords, strings and comments', async () => {
    const js = await loadLanguage('javascript');
    const cs = await loadLanguage('csharp');
    expect(js('const x = "a"; // c').filter((t) => t.kind !== 'plain').map((t) => t.kind)).toEqual(['keyword', 'punct', 'string', 'punct', 'comment']);
    expect(cs('public int N = 1; // c').map((t) => t.kind)).toContain('keyword');
  });
});
