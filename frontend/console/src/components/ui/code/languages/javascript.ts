/**
 * File: javascript.ts
 * On-demand language module for JavaScript and TypeScript-like snippets in node settings (colour only,
 * no parsing): comments, strings (including template literals), numbers, keywords, literals, punctuation.
 */
import { createRuleTokenizer, wordList } from '../ruleTokenizer';

/** Reserved words coloured as keywords. */
const KEYWORDS = ['const', 'let', 'var', 'function', 'return', 'if', 'else', 'for', 'while', 'do', 'switch', 'case', 'break', 'continue', 'new', 'class', 'extends', 'import', 'export', 'from', 'default', 'async', 'await', 'try', 'catch', 'finally', 'throw', 'typeof', 'instanceof', 'in', 'of', 'this', 'void', 'delete', 'yield'];

/** Tokenizes JavaScript text. */
export const tokenizeJavascript = createRuleTokenizer([
  { kind: 'comment', pattern: /\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$)/ },
  { kind: 'string', pattern: /"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\[\s\S])*(?:`|$)/ },
  { kind: 'number', pattern: /\b(?:0[xX][\da-fA-F]+|\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)\b/ },
  { kind: 'boolean', pattern: /\b(?:true|false)\b/ },
  { kind: 'null', pattern: /\b(?:null|undefined)\b/ },
  { kind: 'keyword', pattern: wordList(KEYWORDS) },
  { kind: 'punct', pattern: /[=+\-*/%<>!&|?:;,.()[\]{}]+/ },
]);

export default tokenizeJavascript;
