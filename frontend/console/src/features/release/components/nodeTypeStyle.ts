/**
 * File: nodeTypeStyle.ts
 * The single mapping from a workflow node type to the syntax token that colours its badge in the
 * Live config Structure view, plus the rules that decide how a node property value is displayed
 * (link, inline value or code block, and in which language). Colours come only from the design tokens,
 * through `TOKEN_CLASS`; nothing here names a colour.
 */
import { TOKEN_CLASS, type CodeLanguage, type TokenKind } from '@/shared/ui/code/tokens';

/**
 * Which syntax token colours each node type, grouped by what the node does so related nodes share a hue:
 * integrations (key), AI and sub-workflows (keyword), human and time (number), control flow (boolean),
 * data shaping (string). Terminals and unknown types are neutral (punct).
 */
const NODE_TYPE_TOKEN: Readonly<Record<string, TokenKind>> = {
  'toolkit.http': 'key',
  'tool.run': 'key',
  'file.read_table': 'string',
  'notify.webhook': 'key',
  'harness.turn': 'keyword',
  'agent.invoke': 'keyword',
  'workflow.call': 'keyword',
  'approval.human': 'number',
  'wait.timer': 'number',
  decision: 'boolean',
  'agent.router': 'boolean',
  'loop.foreach': 'boolean',
  'parallel.fork': 'boolean',
  'parallel.join': 'boolean',
  'transform.set': 'string',
  'data.transform': 'string',
  'transform.calculate': 'string',
  terminal: 'punct',
};

/** The id of the terminal node type (a run's end state). */
export const TERMINAL_NODE_TYPE = 'terminal';

/**
 * Returns the badge classes for a node type.
 * @param nodeType The node type id.
 * @returns Tailwind classes: the token's text colour with a matching outline (`border-current`).
 */
export function nodeTypeBadgeClass(nodeType: string): string {
  const kind = NODE_TYPE_TOKEN[nodeType] ?? 'punct';
  return `${TOKEN_CLASS[kind].replace(' italic', '')} border border-current`;
}

/** How one property value should be shown. */
export type PropertyDisplay =
  | { readonly mode: 'link'; readonly href: string }
  | { readonly mode: 'inline'; readonly kind: TokenKind }
  | { readonly mode: 'code'; readonly language: CodeLanguage };

/**
 * Decides how to show one node property.
 * @param key The property name (for example `Url` or `Fields`).
 * @param value The property value, exactly as stored.
 * @returns A link for an http(s) URL, a code block for JSON, expressions, scripts and multi-line text, else a coloured inline value.
 * @remarks
 * Steps:
 * 1. A value that is only an http or https URL is a link.
 * 2. JSON text (an object or array that parses) is a JSON block; a `Fields` property or any value holding a
 *    `{{ binding }}` is an expression block.
 * 3. A property named like a script, SQL query or C# code gets that language; other multi-line text is plain code.
 * 4. Anything else is one coloured inline value: number, true/false, null, or string.
 */
export function describeProperty(key: string, value: string): PropertyDisplay {
  const trimmed = value.trim();
  if (/^https?:\/\/\S+$/i.test(trimmed)) return { mode: 'link', href: trimmed };
  if (/^[[{]/.test(trimmed)) {
    try {
      JSON.parse(trimmed);
      return { mode: 'code', language: 'json' };
    } catch {
      // not JSON: fall through to the other rules
    }
  }
  if (/^(fields|arguments)$/i.test(key) || /\{\{[^}]*\}\}/.test(value)) return { mode: 'code', language: 'expression' };
  if (/sql|query/i.test(key)) return { mode: 'code', language: 'sql' };
  if (/csharp|c#/i.test(key)) return { mode: 'code', language: 'csharp' };
  if (/script|javascript|\bjs\b|code/i.test(key)) return { mode: 'code', language: 'javascript' };
  if (value.includes('\n')) return { mode: 'code', language: 'text' };
  if (/^-?\d+(\.\d+)?([eE][+-]?\d+)?$/.test(trimmed)) return { mode: 'inline', kind: 'number' };
  if (trimmed === 'true' || trimmed === 'false') return { mode: 'inline', kind: 'boolean' };
  if (trimmed === 'null') return { mode: 'inline', kind: 'null' };
  return { mode: 'inline', kind: 'string' };
}
