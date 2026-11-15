/**
 * File: operationSchema.ts
 * Added 2026-11-14 (build-connector-operations-catalog). Pure helpers over an operation's JSON Schema text, shared by
 * the Connectors detail view and the tool editor: pretty-printing for the code viewer, stripping the platform's own
 * `x-operationConfigSchema` keyword from a prefilled input schema (it describes the PINNED tool configuration, not the
 * arguments the model supplies), reading that keyword as a hint for the operation settings, and finding credential
 * scope references (`secureTextRef`) so the UI can show them as references and never as a place to type a secret.
 */

/** The custom keyword HttpApi `request` carries: the schema of the pinned operation settings. */
export const OPERATION_CONFIG_KEYWORD = 'x-operationConfigSchema';

/** The schema property that holds a credential scope reference instead of a literal secret. */
export const SECURE_TEXT_REF = 'secureTextRef';

/** A JSON object as parsed from schema text. */
type JsonObject = Record<string, unknown>;

/**
 * Parses schema text to an object.
 * @param text The JSON text.
 * @returns The object, or null when it is not valid JSON or not an object.
 */
export function parseSchema(text: string): JsonObject | null {
  try {
    const parsed: unknown = JSON.parse(text);
    return typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed) ? (parsed as JsonObject) : null;
  } catch {
    return null;
  }
}

/**
 * Pretty-prints JSON text for the code viewer.
 * @param text The JSON text.
 * @returns Two-space indented JSON, or the text unchanged when it does not parse.
 */
export function prettySchema(text: string): string {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
}

/**
 * Builds the input schema a tool is prefilled with from an operation's input schema.
 * @param inputSchemaJson The operation's input schema text.
 * @returns Pretty JSON with the top-level `x-operationConfigSchema` keyword removed; the text unchanged when it does not parse.
 */
export function prefillInputSchema(inputSchemaJson: string): string {
  const schema = parseSchema(inputSchemaJson);
  if (!schema) return inputSchemaJson;
  const { [OPERATION_CONFIG_KEYWORD]: _removed, ...rest } = schema;
  void _removed;
  return JSON.stringify(rest, null, 2);
}

/** What the operation settings of a tool should look like, read from `x-operationConfigSchema`. */
export interface ConfigHint {
  /** Keys the settings must have. */
  readonly required: readonly string[];
  /** Every key with a short description (allowed values or the schema's own description). */
  readonly fields: ReadonlyArray<{ readonly name: string; readonly description: string }>;
  /** A starter object with each required key set to an empty string or the first allowed value. */
  readonly template: string;
}

/**
 * Reads the pinned-configuration hint of an operation.
 * @param inputSchemaJson The operation's input schema text.
 * @returns The hint, or null when the schema has no `x-operationConfigSchema`.
 * @remarks Steps: parse; take the keyword's `properties` and `required`; describe each property by its enum or description; build a starter template for the required keys only (first enum value, else an empty string).
 */
export function configHintOf(inputSchemaJson: string): ConfigHint | null {
  const schema = parseSchema(inputSchemaJson);
  const config = schema?.[OPERATION_CONFIG_KEYWORD];
  if (typeof config !== 'object' || config === null) return null;
  const c = config as { required?: unknown; properties?: unknown };
  const required = Array.isArray(c.required) ? c.required.filter((k): k is string => typeof k === 'string') : [];
  const props = typeof c.properties === 'object' && c.properties !== null ? (c.properties as Record<string, { description?: unknown; enum?: unknown }>) : {};
  const fields = Object.entries(props).map(([name, p]) => {
    const allowed = Array.isArray(p?.enum) ? `one of ${p.enum.join(', ')}` : '';
    const description = typeof p?.description === 'string' ? p.description : '';
    return { name, description: [allowed, description].filter(Boolean).join('. ') };
  });
  const template: Record<string, string> = {};
  for (const key of required) {
    const first = Array.isArray(props[key]?.enum) ? props[key].enum![0] : '';
    template[key] = typeof first === 'string' ? first : '';
  }
  return { required, fields, template: JSON.stringify(template, null, 2) };
}

/**
 * Finds the credential scope references in an input schema.
 * @param inputSchemaJson The operation's input schema text.
 * @returns How many `secureTextRef` properties the schema declares anywhere (0 when it does not parse).
 * @remarks Walks the whole schema, including `$defs`, so a reference declared in a shared definition is still found.
 */
export function countSecureTextRefs(inputSchemaJson: string): number {
  const schema = parseSchema(inputSchemaJson);
  if (!schema) return 0;
  let count = 0;
  /** Visits one JSON value, counting every `properties.secureTextRef` key. */
  const visit = (value: unknown): void => {
    if (Array.isArray(value)) {
      value.forEach(visit);
    } else if (typeof value === 'object' && value !== null) {
      for (const [key, child] of Object.entries(value)) {
        if (key === 'properties' && typeof child === 'object' && child !== null && SECURE_TEXT_REF in child) count += 1;
        visit(child);
      }
    }
  };
  visit(schema);
  return count;
}
