// File: routerRules.ts
// The pure rules of the Router step ("agent.router", queue step 17.1a, ADR 0007 section 6) as Studio judges them. It mirrors, rule for rule and word for word,
// the server's shared RouterContract.Parse and RouterRules (AgentPlatform.AgentContracts / WorkflowRegistry.Application.Validation), so a Router that Studio accepts is one the
// server accepts and the other way round. Error codes and messages are the server's (ROUTER_FALLBACK_MISSING, ROUTER_LINE_NAME_INVALID and so on).
// Nothing here is a list of line names: the lines are workflow version data, a JSON array in the node's "Lines" property, each { edgeId, name, description }, plus
// "FallbackLine" (a line name). The only fixed things are the bounds that protect the platform (name pattern, lengths, at most 50 lines), which the server also fixes.
// No React and no I/O: the same input always gives the same answer.

/** The Router node type key; matches the server descriptor (nodeTypes.server.json). */
export const ROUTER_TYPE_ID = 'agent.router';

/** The property holding the drawn lines (a JSON array). */
export const ROUTER_LINES_KEY = 'Lines';
/** The property holding the fallback line's name. */
export const ROUTER_FALLBACK_KEY = 'FallbackLine';
/** The optional wait limit property. */
export const ROUTER_TIMEOUT_KEY = 'TimeoutSeconds';

/** Longest line name (the Classifier / Router category id pattern). */
export const ROUTER_MAX_NAME_LENGTH = 64;
/** Longest line description. */
export const ROUTER_MAX_DESCRIPTION_LENGTH = 1000;
/** Most lines one Router may draw. */
export const ROUTER_MAX_LINES = 50;
/** Largest TimeoutSeconds, the same ceiling as every other step. */
export const ROUTER_MAX_TIMEOUT_SECONDS = 86400;
/** Largest Lines text accepted, in bytes (a bound on a hostile or accidental paste). */
const MAX_LINES_BYTES = 128 * 1024;

/** The line-name pattern, identical to the server's. */
export const ROUTER_NAME_PATTERN = /^[A-Za-z0-9_.-]{1,64}$/;

/** One drawn line: the outgoing connection it is on, its name and what belongs on it. */
export interface RouterLine {
  readonly edgeId: string;
  readonly name: string;
  readonly description: string;
}

/** One problem with a Router's own properties or connections: the server's stable code and plain sentence. */
export interface RouterProblem {
  readonly code: string;
  readonly message: string;
}

/** The parsed lines and fallback with every problem found. */
export interface RouterLineSet {
  /** The lines that parsed fully (valid edge, name and description). */
  readonly lines: readonly RouterLine[];
  /** The fallback as authored (trimmed), or null when blank. */
  readonly fallbackLine: string | null;
  readonly problems: readonly RouterProblem[];
}

/** Friendly wording for each error code the server can return for a Router, for messages that arrive without text of their own. */
export const ROUTER_ERROR_MESSAGES: Readonly<Record<string, string>> = {
  ROUTER_FALLBACK_MISSING: 'A Router needs a fallback line: the line it takes when the agent cannot decide. Pick one of the lines.',
  ROUTER_FALLBACK_UNKNOWN: 'The fallback line is not one of the lines drawn on this Router.',
  ROUTER_LINES_INVALID: "The Router's lines are not valid. Each line needs a connection, a name and a description.",
  ROUTER_LINES_TOO_FEW: 'A Router needs at least two lines.',
  ROUTER_LINES_TOO_MANY: `A Router can have at most ${ROUTER_MAX_LINES} lines.`,
  ROUTER_LINE_NAME_INVALID: `Every line needs a name of 1 to ${ROUTER_MAX_NAME_LENGTH} letters, digits, dots, dashes or underscores.`,
  ROUTER_LINE_NAME_DUPLICATE: 'Two lines have the same name. Each line needs its own name.',
  ROUTER_LINE_DESCRIPTION_MISSING: `Every line needs a description of 1 to ${ROUTER_MAX_DESCRIPTION_LENGTH} characters, so the agent knows what belongs on it.`,
  ROUTER_LINE_EDGE_MISSING: 'A line is not drawn on a connection that leaves this step.',
  ROUTER_EDGE_WITHOUT_LINE: 'A connection leaving this step has no line on it, so the agent could never choose it. Name it and describe it, or remove it.',
  ROUTER_LINE_ON_FAILURE_EDGE: 'A line is drawn on a failure connection. A line is a choice; use a normal connection.',
  ROUTER_TIMEOUT_INVALID: `The wait limit must be a whole number of seconds from 0 to ${ROUTER_MAX_TIMEOUT_SECONDS}.`,
  ROUTER_AGENT_UNFIT: 'This agent does not fit a Router. Use an agent made from the Classifier / Router template (no tools).',
  AGENT_PIN_INVALID: "A Router must pin an exact agent version (an id), not a binding or 'latest'.",
  AGENT_PIN_NOT_FOUND: 'The pinned agent version does not exist.',
  AGENT_VERSION_NOT_PUBLISHED: 'The pinned agent version is not published yet. Publish it, or pin a published version.',
  AGENT_ARCHIVED: 'The pinned agent version belongs to an agent that has been archived.',
};

/**
 * Returns the friendly sentence for a Router error code.
 * @param code A server error code.
 * @returns The sentence, or undefined for a code that is not a Router one.
 */
export function routerErrorMessage(code: string): string | undefined {
  return ROUTER_ERROR_MESSAGES[code];
}

/**
 * Reads a string field of a parsed JSON element the way the server does.
 * @param element The parsed element.
 * @param key The field name.
 * @returns The string value, or null when the element is not an object or the field is missing or not text.
 */
function readText(element: unknown, key: string): string | null {
  if (typeof element !== 'object' || element === null || Array.isArray(element)) return null;
  const value = (element as Record<string, unknown>)[key];
  return typeof value === 'string' ? value : null;
}

/**
 * Reads and validates the Router-owned properties of a node (mirrors RouterContract.Parse).
 * @param properties The node's property bag.
 * @returns The parsed lines and fallback with every problem found; never throws.
 * @remarks
 * Steps:
 * 1. A missing, oversized, non-JSON or non-array Lines is ROUTER_LINES_INVALID and nothing else can be judged.
 * 2. Each element needs a non-blank edgeId, a name matching the pattern and a description of 1 to 1000 characters; names are unique.
 * 3. At least two lines (ROUTER_LINES_TOO_FEW) and at most 50 (ROUTER_LINES_TOO_MANY); each connection may carry one line only.
 * 4. FallbackLine is required (ROUTER_FALLBACK_MISSING) and must name a drawn line (ROUTER_FALLBACK_UNKNOWN).
 */
export function parseRouterLines(properties: Readonly<Record<string, string>>): RouterLineSet {
  const problems: RouterProblem[] = [];
  const lines: RouterLine[] = [];
  const fallbackText = properties[ROUTER_FALLBACK_KEY];
  const fallback = fallbackText === undefined || fallbackText.trim() === '' ? null : fallbackText.trim();
  const add = (code: string, message: string) => problems.push({ code, message });

  const linesText = properties[ROUTER_LINES_KEY];
  if (linesText === undefined || linesText.trim() === '') {
    add('ROUTER_LINES_INVALID', 'The Router has no lines. Draw at least two lines and give each a name and a description.');
    return { lines, fallbackLine: fallback, problems };
  }
  if (new TextEncoder().encode(linesText).length > MAX_LINES_BYTES) {
    add('ROUTER_LINES_INVALID', "The Router's lines are too large.");
    return { lines, fallbackLine: fallback, problems };
  }

  let root: unknown;
  try {
    root = JSON.parse(linesText);
  } catch {
    add('ROUTER_LINES_INVALID', "The Router's lines are not valid. Each line needs an edge, a name and a description.");
    return { lines, fallbackLine: fallback, problems };
  }
  if (!Array.isArray(root)) {
    add('ROUTER_LINES_INVALID', "The Router's lines are not valid. Each line needs an edge, a name and a description.");
    return { lines, fallbackLine: fallback, problems };
  }

  const names = new Set<string>();
  const edges = new Set<string>();
  let position = 0;
  for (const element of root) {
    position += 1;
    if (position > ROUTER_MAX_LINES) {
      add('ROUTER_LINES_TOO_MANY', `A Router can have at most ${ROUTER_MAX_LINES} lines.`);
      break;
    }
    const edgeId = readText(element, 'edgeId');
    const name = readText(element, 'name');
    const description = readText(element, 'description');

    if (edgeId === null || edgeId.trim() === '') {
      add('ROUTER_LINES_INVALID', `Line ${position} is not drawn on an outgoing connection.`);
      continue;
    }
    if (edges.has(edgeId)) add('ROUTER_LINES_INVALID', `Line ${position} shares its connection with another line.`);
    edges.add(edgeId);

    if (name === null || !ROUTER_NAME_PATTERN.test(name)) {
      add('ROUTER_LINE_NAME_INVALID', `Line ${position} needs a name of 1 to ${ROUTER_MAX_NAME_LENGTH} letters, digits, dots, dashes or underscores.`);
      continue;
    }
    if (names.has(name)) add('ROUTER_LINE_NAME_DUPLICATE', `Two lines are named '${name}'. Each line needs its own name.`);
    names.add(name);

    if (description === null || description.trim() === '' || description.length > ROUTER_MAX_DESCRIPTION_LENGTH) {
      add('ROUTER_LINE_DESCRIPTION_MISSING', `Line '${name}' needs a description of 1 to ${ROUTER_MAX_DESCRIPTION_LENGTH} characters, so the agent knows what belongs on it.`);
      continue;
    }
    lines.push({ edgeId, name, description });
  }

  if (root.length < 2) add('ROUTER_LINES_TOO_FEW', 'A Router needs at least two lines.');

  if (fallback === null) {
    add('ROUTER_FALLBACK_MISSING', 'A Router needs a fallback line: the line it takes when the agent cannot decide. Pick one of the lines.');
  } else if (!lines.some((l) => l.name === fallback)) {
    add('ROUTER_FALLBACK_UNKNOWN', 'The fallback line is not one of the lines drawn on this Router.');
  }
  return { lines, fallbackLine: fallback, problems };
}

/**
 * Reads the lines of a Router leniently, for drawing: every well-formed entry is kept even when its name or description is blank or invalid.
 * @param text The Lines property text.
 * @returns The entries that are objects with an edge id; an unreadable text gives an empty list.
 * @remarks Steps: parse the JSON array; keep each object with a text edgeId; read name and description as text (blank when missing).
 */
export function readRouterEntries(text: string | undefined): RouterLine[] {
  if (!text || text.trim() === '') return [];
  let root: unknown;
  try {
    root = JSON.parse(text);
  } catch {
    return [];
  }
  if (!Array.isArray(root)) return [];
  const entries: RouterLine[] = [];
  for (const element of root) {
    const edgeId = readText(element, 'edgeId');
    if (edgeId === null || edgeId.trim() === '') continue;
    entries.push({ edgeId, name: readText(element, 'name') ?? '', description: readText(element, 'description') ?? '' });
  }
  return entries;
}

/** The facts about the graph a Router check needs: each outgoing connection with its condition. */
export interface RouterEdge {
  readonly edgeId: string;
  readonly toNodeId: string;
  readonly conditionType: string;
}

/**
 * Checks the lines against the node's outgoing connections (mirrors RouterRules.CheckRouterNodes steps 1 and 2).
 * @param properties The node's property bag.
 * @param outgoing The node's outgoing connections.
 * @returns Every problem: the line-set problems, a line on a missing or OnFailure connection, and a normal connection with no line.
 * @remarks
 * Steps:
 * 1. Parse the lines and fallback; every problem it reports is a problem.
 * 2. Each line's connection must leave the node (ROUTER_LINE_EDGE_MISSING) and must not be OnFailure (ROUTER_LINE_ON_FAILURE_EDGE).
 * 3. When at least one line parsed, every outgoing connection that is not OnFailure must carry a line (ROUTER_EDGE_WITHOUT_LINE).
 */
export function checkRouterConnections(properties: Readonly<Record<string, string>>, outgoing: readonly RouterEdge[]): RouterProblem[] {
  const set = parseRouterLines(properties);
  const problems: RouterProblem[] = [...set.problems];
  for (const line of set.lines) {
    const edge = outgoing.find((e) => e.edgeId === line.edgeId);
    if (!edge) problems.push({ code: 'ROUTER_LINE_EDGE_MISSING', message: `the line '${line.name}' is not drawn on a connection that leaves this step.` });
    else if (edge.conditionType === 'OnFailure') problems.push({ code: 'ROUTER_LINE_ON_FAILURE_EDGE', message: `the line '${line.name}' is drawn on a failure connection. A line is a choice; use a normal connection.` });
  }
  if (set.lines.length > 0) {
    const drawn = new Set(set.lines.map((l) => l.edgeId));
    for (const edge of outgoing.filter((e) => e.conditionType !== 'OnFailure' && !drawn.has(e.edgeId))) {
      problems.push({ code: 'ROUTER_EDGE_WITHOUT_LINE', message: `there is a connection to '${edge.toNodeId}' with no line on it, so the agent could never choose it. Name it and describe it, or remove it.` });
    }
  }
  return problems;
}

/**
 * Checks TimeoutSeconds (mirrors the server rule).
 * @param raw The property text, or undefined.
 * @returns True when it is blank or a whole number from 0 to 86,400.
 */
export function isValidRouterTimeout(raw: string | undefined): boolean {
  if (raw === undefined || raw.trim() === '') return true;
  const text = raw.trim();
  if (!/^[0-9]+$/.test(text)) return false;
  return Number(text) <= ROUTER_MAX_TIMEOUT_SECONDS;
}

/**
 * Checks that an agent version fits the Classifier / Router shape (mirrors RouterContract.CheckAgentShape, without the tool count, which Studio does not know).
 * @param inputSchemaJson The version's input schema text, or null.
 * @param outputSchemaJson The version's output schema text, or null.
 * @returns Null when it fits; otherwise a plain sentence saying why not.
 * @remarks
 * Steps:
 * 1. Both schemas are required.
 * 2. The input must declare item and categories and require nothing else.
 * 3. The output must declare category and reason and require nothing beyond those and the optional confidence.
 */
export function routerAgentShapeProblem(inputSchemaJson: string | null, outputSchemaJson: string | null): string | null {
  if (!inputSchemaJson || inputSchemaJson.trim() === '' || !outputSchemaJson || outputSchemaJson.trim() === '') {
    return 'This agent has no input and output schema. A Router needs an agent built for classifying, such as one made from the Classifier / Router template.';
  }
  return schemaProblem(inputSchemaJson, ['item', 'categories'], ['item', 'categories'], 'input') ?? schemaProblem(outputSchemaJson, ['category', 'reason'], ['category', 'reason', 'confidence'], 'output');
}

/**
 * Checks one agent schema: an object that declares the wanted properties and requires only the allowed ones.
 * @param schemaJson The schema text.
 * @param mustDeclare Property names it must declare.
 * @param mayRequire Property names it may list as required.
 * @param which "input" or "output", for the message.
 * @returns A sentence, or null when the schema fits.
 */
function schemaProblem(schemaJson: string, mustDeclare: readonly string[], mayRequire: readonly string[], which: string): string | null {
  let root: unknown;
  try {
    root = JSON.parse(schemaJson);
  } catch {
    return `This agent's ${which} schema cannot be read.`;
  }
  const properties = typeof root === 'object' && root !== null && !Array.isArray(root) ? (root as Record<string, unknown>).properties : undefined;
  if (typeof properties !== 'object' || properties === null || Array.isArray(properties)) {
    return `This agent's ${which} is not an object with properties, so it is not a Classifier / Router agent.`;
  }
  for (const name of mustDeclare) {
    if (!(name in properties)) return `This agent's ${which} does not have a '${name}' field, so it does not fit a Router. Use an agent made from the Classifier / Router template.`;
  }
  const required = (root as Record<string, unknown>).required;
  if (Array.isArray(required)) {
    for (const entry of required) {
      if (typeof entry !== 'string' || !mayRequire.includes(entry)) return `This agent's ${which} requires a field ('${String(entry)}') a Router cannot supply, so it does not fit a Router.`;
    }
  }
  return null;
}
