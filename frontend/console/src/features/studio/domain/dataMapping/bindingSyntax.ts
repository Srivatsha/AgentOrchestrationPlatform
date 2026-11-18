// File: bindingSyntax.ts
// The Studio-side parser for the data-flow binding syntax. It is a field-for-field mirror of the
// Agent Runner's BindingTemplate.cs (src/AgentRunner/AgentPlatform.AgentRunner.Application/Bindings), which is
// the authority at runtime; keep the two in step (bindingSyntax.test.ts and BindingTests.cs pin the
// same cases).
//
//   {{input.amount}}                 a field of the workflow run's input payload
//   {{nodes.fetch_xe.output.body}}   a field of an earlier node's output
//   {{assets.ApiBaseUrl}}            a (non-credential) project/tenant asset
//   {{item.sku}} {{index}} {{count}} the current element inside a for-each body
//
// A binding is a REFERENCE, never code: the grammar allows a root keyword followed by dotted names
// and [n] indexes - no operators, calls, quotes or pipes - so there is nothing to evaluate and
// injection-shaped text simply fails to parse. A backslash before the opening braces yields a literal
// "{{". A missing value at runtime fails the node with a message; it is never silently blank.
//
// GRAMMAR
//   reference := "input" path | "item" path | "index" | "count"
//              | "nodes" "." id "." "output" path | "assets" "." id path
//   path      := ( "." name | "[" digits "]" )*
//   name      := [A-Za-z_][A-Za-z0-9_]*       id := [A-Za-z0-9_-]+

/** What a reference is rooted at. */
export type BindingRoot = 'input' | 'node' | 'asset' | 'item' | 'index' | 'count';

/** One step below the root: a property name or an array index. */
export type PathStep = { readonly name: string } | { readonly index: number };

/** A parsed reference. */
export interface BindingReference {
  readonly root: BindingRoot;
  /** Node id (root 'node') or asset name (root 'asset'). */
  readonly id?: string;
  readonly steps: readonly PathStep[];
  /** The canonical text between the braces. */
  readonly text: string;
}

/** A literal run or a reference. */
export type BindingSegment = { readonly literal: string } | { readonly reference: BindingReference };

/** Mirrors BindingTemplate.MaxTemplateLength. */
export const MAX_TEMPLATE_LENGTH = 16_384;
/** Mirrors BindingTemplate.MaxReferences. */
export const MAX_REFERENCES = 64;
/** Mirrors BindingTemplate.MaxPathSteps. */
export const MAX_PATH_STEPS = 16;

/** Parse outcome: either segments or an author-readable error. */
export type ParseResult = { readonly ok: true; readonly segments: readonly BindingSegment[] } | { readonly ok: false; readonly error: string };

/** True when the text contains the opening marker and so needs parsing at all (runner: BindingTemplate.ContainsBinding). */
export function containsBinding(text: string | undefined): boolean {
  return text !== undefined && text.includes('{{');
}

const isWordChar = (c: string): boolean => /[A-Za-z0-9_]/.test(c);

/** Reads a run of name characters starting at pos. */
function readWord(s: string, pos: number, allowDash: boolean): { word: string; pos: number } {
  let end = pos;
  while (end < s.length && (isWordChar(s[end]) || (allowDash && s[end] === '-'))) end++;
  return { word: s.slice(pos, end), pos: end };
}

/** Parses the text between the braces. Must accept and reject exactly what the Runner's BindingTemplate does, or Studio would approve a binding the run then fails. */
function parseReference(inner: string): { ok: true; reference: BindingReference } | { ok: false; error: string } {
  if (inner.length === 0) return { ok: false, error: 'the binding is empty.' };

  let r = readWord(inner, 0, false);
  const rootWord = r.word;
  let pos = r.pos;
  let root: BindingRoot;
  let id: string | undefined;

  /** Consumes the dot between two parts of a reference, returning an error message if it is missing. */
  const expectDot = (): string | null => {
    if (inner[pos] === '.') {
      pos++;
      return null;
    }
    return `expected '.' at position ${pos}.`;
  };

  switch (rootWord) {
    case 'input':
      root = 'input';
      break;
    case 'item':
      root = 'item';
      break;
    case 'index':
      root = 'index';
      break;
    case 'count':
      root = 'count';
      break;
    case 'nodes': {
      root = 'node';
      let err = expectDot();
      if (err) return { ok: false, error: err };
      r = readWord(inner, pos, true);
      if (r.word.length === 0) return { ok: false, error: "expected a node id after 'nodes.'." };
      id = r.word;
      pos = r.pos;
      err = expectDot();
      if (err) return { ok: false, error: err };
      r = readWord(inner, pos, false);
      pos = r.pos;
      if (r.word !== 'output') return { ok: false, error: `expected 'output' after 'nodes.${id}.' (only a node's output can be referenced).` };
      break;
    }
    case 'assets': {
      root = 'asset';
      const err = expectDot();
      if (err) return { ok: false, error: err };
      r = readWord(inner, pos, true);
      if (r.word.length === 0) return { ok: false, error: "expected an asset name after 'assets.'." };
      id = r.word;
      pos = r.pos;
      break;
    }
    default:
      return {
        ok: false,
        error: rootWord.length === 0
          ? 'a binding must start with input, nodes, assets, item, index or count.'
          : `unknown root '${rootWord}'; a binding must start with input, nodes, assets, item, index or count.`,
      };
  }

  const steps: PathStep[] = [];
  while (pos < inner.length) {
    if (inner[pos] === '.') {
      pos++;
      r = readWord(inner, pos, false);
      if (r.word.length === 0 || /[0-9]/.test(r.word[0])) return { ok: false, error: `expected a property name after '.' at position ${pos}.` };
      steps.push({ name: r.word });
      pos = r.pos;
    } else if (inner[pos] === '[') {
      const end = inner.indexOf(']', pos);
      const digits = end < 0 ? '' : inner.slice(pos + 1, end);
      if (end < 0 || !/^[0-9]+$/.test(digits)) return { ok: false, error: `expected a whole-number index like [0] at position ${pos}.` };
      steps.push({ index: Number(digits) });
      pos = end + 1;
    } else {
      return { ok: false, error: `unexpected character '${inner[pos]}' at position ${pos}; only names, '.' and [n] are allowed (bindings are references, not expressions).` };
    }
    if (steps.length > MAX_PATH_STEPS) return { ok: false, error: `the path is deeper than ${MAX_PATH_STEPS} steps.` };
  }

  if ((root === 'index' || root === 'count') && steps.length > 0) {
    return { ok: false, error: `'${rootWord}' is a single number and has no sub-path.` };
  }

  return { ok: true, reference: { root, id, steps, text: inner } };
}

/** Parses a property value into literal and reference segments. */
export function parseBindingTemplate(text: string): ParseResult {
  if (text.length > MAX_TEMPLATE_LENGTH) {
    return { ok: false, error: `The value is ${text.length} characters long; bindings are only supported in values up to ${MAX_TEMPLATE_LENGTH}.` };
  }

  const segments: BindingSegment[] = [];
  let literal = '';
  let references = 0;
  let i = 0;

  while (i < text.length) {
    if (text[i] === '\\' && text[i + 1] === '{' && text[i + 2] === '{') {
      literal += '{{';
      i += 3;
      continue;
    }
    if (text[i] === '{' && text[i + 1] === '{') {
      const close = text.indexOf('}}', i + 2);
      if (close < 0) return { ok: false, error: `Unterminated opening braces at position ${i}: a binding must end with closing braces.` };
      if (++references > MAX_REFERENCES) return { ok: false, error: `A value may hold at most ${MAX_REFERENCES} bindings.` };
      const inner = text.slice(i + 2, close).trim();
      const parsed = parseReference(inner);
      if (!parsed.ok) return { ok: false, error: `Invalid binding '${inner}': ${parsed.error}` };
      if (literal.length > 0) {
        segments.push({ literal });
        literal = '';
      }
      segments.push({ reference: parsed.reference });
      i = close + 2;
      continue;
    }
    literal += text[i];
    i++;
  }
  if (literal.length > 0) segments.push({ literal });
  return { ok: true, segments };
}

/** Every reference in a value (empty when there are none or it does not parse). */
export function findBindingReferences(text: string | undefined): BindingReference[] {
  if (!containsBinding(text)) return [];
  const parsed = parseBindingTemplate(text!);
  if (!parsed.ok) return [];
  return parsed.segments.flatMap((s) => ('reference' in s ? [s.reference] : []));
}

/** True when the whole value is exactly one reference (the "typed" case). */
export function isSingleReference(text: string): boolean {
  const parsed = parseBindingTemplate(text.trim());
  return parsed.ok && parsed.segments.length === 1 && 'reference' in parsed.segments[0];
}

/** Builds the text to insert for a node output field: {{nodes.id.output.field}} (the field may be empty for the whole output). */
export function nodeOutputBinding(nodeId: string, field?: string): string {
  return `{{nodes.${nodeId}.output${field ? `.${field}` : ''}}}`;
}

/** Builds {{assets.Name}}. */
export function assetBinding(name: string): string {
  return `{{assets.${name}}}`;
}

/** Builds {{input.path}} (path may be empty for the whole input). */
export function inputBinding(path?: string): string {
  return `{{input${path ? `.${path.replace(/^\./, '')}` : ''}}}`;
}

/** True when an asset name can be addressed by the grammar (letters, digits, underscore, dash). */
export function isBindableAssetName(name: string): boolean {
  return /^[A-Za-z0-9_-]+$/.test(name);
}
