/**
 * File: browserTool.ts
 * Added 2026-11-19 (build-browser-engine). Pure helpers behind the tool editor's browser path: the constants that name the
 * Browser engine and the BrowserAutomation connector, reading an operation's declared parameters from its catalog input
 * schema, reading and writing the fixed `secureTextRef` (a CREDENTIAL ASSET name and a field, never a value; Updated 2026-11-25,
 * build-destination-simplification: it replaced the credential scope name), the host a secure value may be typed on, and a preview of the CLOSED schema the model is offered once some parameters are fixed.
 * The server derives and enforces the real schema (BrowserToolRules); this preview only shows the author what to expect.
 * No React and no I/O.
 */
import type { OperationParameter } from './manifestForm';

/** The engine of a Browser definition. */
export const BROWSER_ENGINE = 'Browser';

/** The provider of a Browser definition. */
export const BROWSER_PROVIDER = 'playwright';

/** The connector type of the browser operations in the catalog and of a saved browser tool. */
export const BROWSER_CONNECTOR_TYPE = 'BrowserAutomation';

/** The only operation that may carry secure text. */
export const SECURE_TEXT_OPERATION = 'type_into';

/** The fixed parameter that holds a credential scope reference. */
export const SECURE_TEXT_REF_NAME = 'secureTextRef';

/** Which credential field secure text types. */
export type SecureField = 'username' | 'password';

/** The fixed secure reference as the save route takes it. */
export interface SecureTextRef {
  /** The name of a Credential asset (a pointer to a vault scope, never a secret). Empty for a version saved before assets were used. */
  credentialAsset: string;
  field: SecureField;
  /** Only for an older version that named a credential scope directly; shown read-only. */
  legacyScope?: string;
}

/** A JSON object as parsed from text. */
type JsonObject = Record<string, unknown>;

/**
 * Parses text to a JSON object.
 * @param text JSON text.
 * @returns The object, or null.
 */
function parseObject(text: string | null | undefined): JsonObject | null {
  if (!text) return null;
  try {
    const v: unknown = JSON.parse(text);
    return typeof v === 'object' && v !== null && !Array.isArray(v) ? (v as JsonObject) : null;
  } catch {
    return null;
  }
}

/**
 * Lists the parameters an operation declares that an author may fix to a plain value.
 * @param inputSchemaJson The operation's catalog input schema text.
 * @returns Scalar properties (string, integer, number, boolean) in schema order; objects, arrays and the secure reference are left out (the secure reference has its own control).
 */
export function readSchemaParameters(inputSchemaJson: string): OperationParameter[] {
  const schema = parseObject(inputSchemaJson);
  const props = schema && typeof schema.properties === 'object' && schema.properties !== null ? (schema.properties as JsonObject) : {};
  const required = Array.isArray(schema?.required) ? (schema?.required as unknown[]) : [];
  const out: OperationParameter[] = [];
  for (const [name, def] of Object.entries(props)) {
    if (name === SECURE_TEXT_REF_NAME) continue;
    const d = typeof def === 'object' && def !== null ? (def as JsonObject) : {};
    const type = typeof d.type === 'string' ? d.type : 'string';
    if (!['string', 'integer', 'number', 'boolean'].includes(type)) continue;
    out.push({
      name,
      type,
      required: required.includes(name),
      description: typeof d.description === 'string' ? d.description : '',
      enumValues: Array.isArray(d.enum) ? (d.enum as unknown[]).map((v) => String(v)) : [],
    });
  }
  return out;
}

/**
 * Reads the secure reference out of a stored fixed-parameters text.
 * @param fixedParametersJson The version's fixedParametersJson.
 * @returns The reference, or null when there is none or it is malformed.
 */
export function secureTextRefFromJson(fixedParametersJson: string | null | undefined): SecureTextRef | null {
  const fixed = parseObject(fixedParametersJson);
  const ref = fixed?.[SECURE_TEXT_REF_NAME];
  if (typeof ref !== 'object' || ref === null) return null;
  const r = ref as JsonObject;
  const field = r.field === 'username' ? 'username' : 'password';
  if (typeof r.credentialAsset === 'string') return { credentialAsset: r.credentialAsset, field };
  return typeof r.credentialScope === 'string' ? { credentialAsset: '', field, legacyScope: r.credentialScope } : null;
}

/**
 * Gets the host secure text may be typed on today.
 * @param startUrl The connection's start URL (its base URL).
 * @returns The host name, or an empty string when the URL cannot be read.
 */
export function allowedHostOf(startUrl: string | null | undefined): string {
  if (!startUrl) return '';
  try {
    return new URL(startUrl).hostname;
  } catch {
    return '';
  }
}

/**
 * Previews the closed schema the model is offered.
 * @param operationSchemaJson The operation's catalog input schema text.
 * @param fixedNames The names the tool fixes.
 * @param secure True when the tool types secure text (the model then loses `text`, and never sees `secureTextRef`).
 * @returns Pretty JSON: the operation's schema without fixed names, without `secureTextRef`, `additionalProperties` false; the text unchanged when it does not parse.
 * @remarks Steps: parse; drop each fixed name, the secure reference and (when secure) `text` from the properties and from `required`; close the schema.
 */
export function previewModelSchema(operationSchemaJson: string, fixedNames: readonly string[], secure: boolean): string {
  const schema = parseObject(operationSchemaJson);
  if (!schema) return operationSchemaJson;
  const hidden = new Set<string>([...fixedNames, SECURE_TEXT_REF_NAME, ...(secure ? ['text'] : [])]);
  const props = typeof schema.properties === 'object' && schema.properties !== null ? (schema.properties as JsonObject) : {};
  const properties = Object.fromEntries(Object.entries(props).filter(([k]) => !hidden.has(k)));
  const required = (Array.isArray(schema.required) ? (schema.required as unknown[]) : []).filter((r) => typeof r === 'string' && !hidden.has(r));
  const next: JsonObject = { ...schema, properties, additionalProperties: false };
  if (required.length > 0) next.required = required;
  else delete next.required;
  return JSON.stringify(next, null, 2);
}

/**
 * Builds the manifest of a new Browser definition (the same shape the platform's BrowserDefinitionRules.Manifest builds).
 * @param displayName The display name.
 * @param description The description (a short default is used when empty).
 * @returns A manifest object: engine Browser, provider playwright, no auth, no operations (they belong to the engine and the catalog), and the closed connection-parameter schema; the server validates it again.
 */
export function browserDefinitionManifest(displayName: string, description: string): Record<string, unknown> {
  return {
    manifestVersion: 1,
    engine: BROWSER_ENGINE,
    provider: BROWSER_PROVIDER,
    version: '1.0.0',
    display: { name: displayName, description: description === '' ? 'A browser connection.' : description, iconKey: 'generic' },
    auth: { type: 'none' },
    connectionParameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        outboundHosts: { type: 'array', description: "Deprecated and ignored (no effect): pages may reach any address except the fixed protections; network egress is the enterprise network's job." },
        sessionMode: { type: 'string', enum: ['perRun', 'perNode', 'run', 'node'] },
        acceptDownloads: { type: 'boolean' },
        screenshotOnFailure: { type: 'boolean' },
        screenshotPerStep: { type: 'boolean' },
        trace: { type: 'boolean' },
      },
    },
    operations: [],
  };
}
