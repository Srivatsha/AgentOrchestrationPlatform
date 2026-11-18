/**
 * File: expression.ts
 * On-demand language module for workflow expressions and bindings: the `{{nodes.x.output.y}}` form, and
 * the `name = value` lines of a Transform node's Fields. Bindings are coloured as a unit (keyword),
 * `name =` heads as keys, `#` lines as comments, with quoted strings, numbers and literals as in JSON.
 */
import { createRuleTokenizer } from '../ruleTokenizer';

/** Tokenizes expression text. */
export const tokenizeExpression = createRuleTokenizer([
  { kind: 'comment', pattern: /^[ \t]*#[^\n]*/m },
  { kind: 'keyword', pattern: /\{\{[^}\n]*\}\}/ },
  { kind: 'key', pattern: /^[ \t]*[A-Za-z_][\w.-]*(?=[ \t]*=)/m },
  { kind: 'string', pattern: /"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'/ },
  { kind: 'number', pattern: /-?\b\d+(?:\.\d+)?\b/ },
  { kind: 'boolean', pattern: /\b(?:true|false)\b/ },
  { kind: 'null', pattern: /\bnull\b/ },
  { kind: 'punct', pattern: /[=+\-*/%<>!&|?:,.()[\]{}]+/ },
]);

export default tokenizeExpression;
