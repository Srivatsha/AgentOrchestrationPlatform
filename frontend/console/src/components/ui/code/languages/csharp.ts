/**
 * File: csharp.ts
 * On-demand language module for C# snippets in node settings (colour only): comments, strings
 * (regular, verbatim and interpolated openers), numbers, keywords, literals, punctuation.
 */
import { createRuleTokenizer, wordList } from '../ruleTokenizer';

/** Keywords coloured as keywords. */
const KEYWORDS = ['using', 'namespace', 'class', 'struct', 'interface', 'enum', 'public', 'private', 'protected', 'internal', 'static', 'readonly', 'void', 'var', 'new', 'return', 'if', 'else', 'for', 'foreach', 'while', 'do', 'switch', 'case', 'break', 'continue', 'try', 'catch', 'finally', 'throw', 'async', 'await', 'int', 'long', 'string', 'bool', 'double', 'decimal', 'object', 'this', 'base', 'is', 'as', 'in', 'out', 'ref', 'get', 'set', 'override', 'virtual', 'abstract', 'sealed', 'record'];

/** Tokenizes C# text. */
export const tokenizeCsharp = createRuleTokenizer([
  { kind: 'comment', pattern: /\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$)/ },
  { kind: 'string', pattern: /@"(?:[^"]|"")*(?:"|$)|[$]*"(?:[^"\\\n]|\\.)*"/ },
  { kind: 'number', pattern: /\b\d+(?:\.\d+)?[fFdDmMlLuU]?\b/ },
  { kind: 'boolean', pattern: /\b(?:true|false)\b/ },
  { kind: 'null', pattern: /\bnull\b/ },
  { kind: 'keyword', pattern: wordList(KEYWORDS) },
  { kind: 'punct', pattern: /[=+\-*/%<>!&|?:;,.()[\]{}]+/ },
]);

export default tokenizeCsharp;
