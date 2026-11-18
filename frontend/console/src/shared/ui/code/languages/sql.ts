/**
 * File: sql.ts
 * On-demand language module for SQL snippets (colour only): `--` and block comments, single-quoted
 * strings, numbers, case-insensitive keywords, NULL and booleans, punctuation.
 */
import { createRuleTokenizer, wordList } from '../ruleTokenizer';

/** Keywords coloured case-insensitively. */
const KEYWORDS = ['select', 'from', 'where', 'and', 'or', 'not', 'insert', 'into', 'values', 'update', 'set', 'delete', 'join', 'inner', 'left', 'right', 'outer', 'full', 'cross', 'on', 'group', 'by', 'order', 'having', 'limit', 'top', 'as', 'distinct', 'union', 'all', 'in', 'is', 'like', 'between', 'exists', 'case', 'when', 'then', 'else', 'end', 'with', 'create', 'table', 'alter', 'drop', 'asc', 'desc', 'count', 'sum', 'min', 'max', 'avg'];

/** Tokenizes SQL text. */
export const tokenizeSql = createRuleTokenizer([
  { kind: 'comment', pattern: /--[^\n]*|\/\*[\s\S]*?(?:\*\/|$)/ },
  { kind: 'string', pattern: /'(?:[^']|'')*(?:'|$)/ },
  { kind: 'number', pattern: /\b\d+(?:\.\d+)?\b/ },
  { kind: 'null', pattern: /\bnull\b/i },
  { kind: 'boolean', pattern: /\b(?:true|false)\b/i },
  { kind: 'keyword', pattern: wordList(KEYWORDS, true) },
  { kind: 'punct', pattern: /[=+\-*/%<>!&|;,.()[\]]+/ },
]);

export default tokenizeSql;
