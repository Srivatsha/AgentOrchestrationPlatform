/**
 * File: operationFields.ts
 * Added 2026-11-15 (build-connector-operations-catalog, Studio half). Pure helpers for the Toolkit Action node: the
 * operations catalog as Studio validation sees it (`OperationAvailability`), the operation a node effectively names
 * (a missing key on HttpApi means `request`, like tools), and the simple form fields an operation's input schema
 * yields (string, number, integer, boolean, enum). Anything else (objects, arrays, references) is reported as
 * unsupported so the editor can show the schema read-only instead of guessing. No I/O, no React.
 */
import type { ConnectorOperation, OperationStatus } from '../../../api/IConnectorOperationsClient';
import { isInternalOperation } from '../../../api/pickableOperation';
import { parseSchema } from '../../../components/agenthub/operationSchema';

/** The connector that has a default operation, and the key of that operation. */
export const HTTP_API_CONNECTOR = 'HttpApi';
export const HTTP_REQUEST_OPERATION = 'request';

/** What Studio needs to know about one operation to validate a node. */
export interface OperationInfo {
  readonly status: OperationStatus;
  readonly inputSchemaJson: string;
  /** True for an engine-only operation (never pickable); Studio validation refuses a node that names it. */
  readonly isInternal?: boolean;
}

/** Connector type -> operation key -> info; a connector with no entry, or no Available operation, cannot be used. */
export type OperationAvailability = ReadonlyMap<string, ReadonlyMap<string, OperationInfo>>;

/**
 * Builds the availability map from the operations catalog.
 * @param operationsByConnector Each connector type with its operations (every status).
 * @returns The map used by the Toolkit Action node's validation.
 */
export function buildOperationAvailability(operationsByConnector: Readonly<Record<string, readonly ConnectorOperation[]>>): OperationAvailability {
  return new Map(
    Object.entries(operationsByConnector).map(([type, ops]) => [type, new Map(ops.map((o) => [o.operationKey, { status: o.status, inputSchemaJson: o.inputSchemaJson, isInternal: isInternalOperation({ ...o, connectorType: type }) } as OperationInfo]))]),
  );
}

/**
 * Reads which connector and operation a node names.
 * @param properties The node's property bag.
 * @returns The connector (default HttpApi) and the operation key (default `request` for HttpApi, otherwise empty).
 */
export function effectiveOperation(properties: Readonly<Record<string, string>>): { connector: string; operation: string } {
  // Ordinal and untrimmed, like the server rule ConnectorOperationRule.HasRuntime: only a whitespace-only (or absent) value counts as blank.
  const rawType = properties.ConnectorType ?? '';
  const rawKey = properties.ConnectorOperationKey ?? '';
  const connector = rawType.trim() === '' ? HTTP_API_CONNECTOR : rawType;
  const operation = rawKey.trim() !== '' ? rawKey : (connector === HTTP_API_CONNECTOR ? HTTP_REQUEST_OPERATION : '');
  return { connector, operation };
}

/** True when the node runs HttpApi `request`, the one operation that uses Url, Method and Body. */
export function isHttpRequest(properties: Readonly<Record<string, string>>): boolean {
  const { connector, operation } = effectiveOperation(properties);
  return connector === HTTP_API_CONNECTOR && operation === HTTP_REQUEST_OPERATION;
}

/**
 * Node property names a generated field must never use, because they are the node's own properties (exact, case-sensitive match):
 * the connector and operation choice, the credential scope, the HttpApi request properties, and the retry keys.
 */
export const RESERVED_NODE_PROPERTIES: ReadonlySet<string> = new Set([
  'ConnectorType', 'ConnectorOperationKey', 'ScopeName', 'Url', 'Method', 'Body', 'MaxAttempts', 'BackoffSeconds', 'TimeoutSeconds',
]);

/** One form field generated from an operation's input schema. */
export interface OperationField {
  readonly name: string;
  readonly kind: 'string' | 'number' | 'boolean' | 'enum';
  readonly required: boolean;
  readonly description: string;
  readonly enumValues: readonly string[];
}

/** The fields the form can render and the schema properties it cannot. */
export interface OperationFields {
  readonly fields: readonly OperationField[];
  /** Names of properties whose type the form cannot render (object, array, reference, no type). */
  readonly unsupported: readonly string[];
}

/**
 * Generates form fields from an operation's input schema.
 * @param inputSchemaJson The operation's input schema text.
 * @returns The renderable fields and the names the form cannot render; both empty when the text is not an object schema.
 * @remarks Steps: parse; read `properties` and `required`; an enum of strings becomes `enum`; type string, number, integer (as number) and boolean become fields; everything else is unsupported, as is any property named like a reserved node property (see RESERVED_NODE_PROPERTIES). The platform-only `x-operationConfigSchema` keyword is not a property, so it never appears.
 */
export function operationFieldsOf(inputSchemaJson: string): OperationFields {
  const schema = parseSchema(inputSchemaJson);
  const props = schema?.properties;
  if (typeof props !== 'object' || props === null || Array.isArray(props)) return { fields: [], unsupported: [] };
  const required = Array.isArray(schema?.required) ? (schema.required as unknown[]).filter((k): k is string => typeof k === 'string') : [];
  const fields: OperationField[] = [];
  const unsupported: string[] = [];
  for (const [name, raw] of Object.entries(props as Record<string, unknown>)) {
    const p = (typeof raw === 'object' && raw !== null ? raw : {}) as { type?: unknown; enum?: unknown; description?: unknown };
    const description = typeof p.description === 'string' ? p.description : '';
    if (RESERVED_NODE_PROPERTIES.has(name)) {
      // A field with this name would overwrite the node's own property of the same name (for example Url or ConnectorType).
      unsupported.push(name);
      continue;
    }
    const base = { name, required: required.includes(name), description };
    if (Array.isArray(p.enum) && p.enum.length > 0 && p.enum.every((v) => typeof v === 'string')) fields.push({ ...base, kind: 'enum', enumValues: p.enum as string[] });
    else if (p.type === 'string') fields.push({ ...base, kind: 'string', enumValues: [] });
    else if (p.type === 'number' || p.type === 'integer') fields.push({ ...base, kind: 'number', enumValues: [] });
    else if (p.type === 'boolean') fields.push({ ...base, kind: 'boolean', enumValues: [] });
    else unsupported.push(name);
  }
  return { fields, unsupported };
}
