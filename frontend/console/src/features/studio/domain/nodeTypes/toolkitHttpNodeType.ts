// File: toolkitHttpNodeType.ts
// The "toolkit.http" node type - the one Toolkit action node type the real Agent Runner executes
// (AgentPlatform.AgentRunner.Infrastructure.NodeExecutors.ToolkitActionNodeExecutor.NodeType), and
// the exact node type the atlas §02 sample graph and WorkflowReplayTests both use for every real
// toolkit call. ToolkitActionNodeOptions.FromProperties (the real C# options parser) reads a
// per-node "ConnectorType" (default "HttpApi") and "ConnectorOperationKey" (default "request" for
// HttpApi) to pick which Toolkit connector operation handles the call, so the palette needs ONE
// node type, not one per connector.
// Updated 2026-11-15 (build-connector-operations-catalog, Studio half): the node now follows the
// server descriptor exactly. The editor shows connector -> operation -> that operation's fields
// (see ConnectorOperationPicker.tsx); Url, Method and Body belong to the HttpApi `request`
// operation only, so Url stays `required: true` in the schema (parity with the descriptor) but
// validate() asks for it only for HttpApi `request`. A connector or operation that is not
// Available in the operations catalog is refused with CONNECTOR_NOT_AVAILABLE or
// OPERATION_NOT_AVAILABLE (the server's own codes); when the catalog could not be read the
// availability is unknown and those checks are skipped, never guessed.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { effectiveOperation, isHttpRequest, operationFieldsOf, type OperationAvailability } from './operationFields';
import { CONTINUE_ON_FAILURE_SCHEMA, RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** The real, replay-proven node type id - must match ToolkitActionNodeExecutor.NodeType exactly. */
export const TOOLKIT_HTTP_TYPE_ID = 'toolkit.http';

/** The properties that belong to the HttpApi `request` operation only. */
const HTTP_REQUEST_KEYS: ReadonlySet<string> = new Set(['Url', 'Method', 'Body']);

/**
 * Builds the "toolkit.http" node type definition.
 *
 * @param _catalogConnectorTypes The connector type keys of the legacy palette catalog. Kept so existing callers keep
 *   working; the connector is now a free string chosen in the editor from the operations catalog, so this no longer
 *   constrains ConnectorType (the descriptor lists no allowed values).
 * @param availability The operations catalog as Studio validation sees it, or undefined when it has not loaded or could not be read.
 * @returns The node type definition.
 * @remarks
 * Steps:
 * 1. The schema mirrors the server descriptor property for property (Url required, Method enum, Body, ConnectorType, ConnectorOperationKey, ScopeName, plus the retry keys).
 * 2. validate() refuses a connector or operation that the catalog says is not Available, then checks the generic schema with Url required only for HttpApi `request`, then the required fields of another operation's input schema, then the retry policy.
 */
export function buildToolkitHttpNodeType(_catalogConnectorTypes: readonly string[], availability?: OperationAvailability): INodeTypeDefinition {
  const schema: JsonSchema = {
    Url: { type: 'string', title: 'URL', required: true, role: 'input', bindable: true, description: 'HttpApi request operation. Absolute target URL, checked by the real connector: cloud metadata, link-local and platform-internal addresses are always refused.' },
    Body: { type: 'string', title: 'Request body (optional)', role: 'input', bindable: true, description: 'HttpApi request operation. Request body text, sent as given.' },
    Method: { type: 'enum', title: 'HTTP Method', default: 'GET', role: 'config', enumValues: ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'], description: 'HttpApi request operation. The HTTP method.' },
    ConnectorType: {
      type: 'string',
      title: 'Connector',
      default: 'HttpApi',
      role: 'config',
      picker: 'connector',
      description: 'Which Agent Toolkit connector handles this call, chosen from the connector catalog. A connector with no available operation cannot be used.',
    },
    ConnectorOperationKey: {
      type: 'string',
      title: 'Operation',
      default: 'request',
      role: 'config',
      picker: 'connectorOperation',
      description: 'Which operation of the connector runs, chosen from its catalog entry. A planned operation cannot be used.',
    },
    ScopeName: { type: 'string', title: 'Credential scope', default: 'invoke', role: 'config', credentialScope: true, description: 'Which credential scope the Credential Broker checks out for this call. Pick a Credential asset to fill this in; the secret itself is never visible here or in any value.' },
    ...RETRY_POLICY_SCHEMA,
    ...CONTINUE_ON_FAILURE_SCHEMA,
  };

  /** What a toolkit.http node produces when it runs - authoring-time documentation only, see getOutputSchema's own doc comment on INodeTypeDefinition. */
  const outputSchema: JsonSchema = {
    // Exact runtime names (HttpApiConnector emits {statusCode, body}); body is JSON text, so deeper paths like body.rate also work.
    statusCode: { type: 'number', title: 'Status code', role: 'output' },
    body: { type: 'string', title: 'Response body', role: 'output' },
  };

  /**
   * Checks the connector and operation against the operations catalog.
   * @param node The node.
   * @returns CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE issues; none when the catalog is unknown or the choice is Available.
   */
  function availabilityIssues(node: GraphNode): ValidationIssue[] {
    if (!availability) return [];
    const { connector, operation } = effectiveOperation(node.properties);
    const operations = availability.get(connector);
    const anyAvailable = operations ? [...operations.values()].some((o) => o.status === 'Available' && !o.isInternal) : false;
    if (!anyAvailable) {
      return [
        {
          severity: 'blocking',
          code: 'CONNECTOR_NOT_AVAILABLE',
          message: `${TOOLKIT_HTTP_TYPE_ID} node "${node.nodeId}" uses connector "${connector}", which has no Available operation: it is described only and the platform cannot run it yet. Choose a connector that has an Available operation.`,
          nodeId: node.nodeId,
        },
      ];
    }
    if (operations?.get(operation)?.isInternal === true || (connector === 'HttpApi' && operation === 'definition')) {
      return [
        {
          severity: 'blocking',
          code: 'OPERATION_NOT_AVAILABLE',
          message: `${TOOLKIT_HTTP_TYPE_ID} node "${node.nodeId}" names operation "${operation}" of connector "${connector}", which is internal (used by the platform engine) and cannot be chosen directly. Choose another operation.`,
          nodeId: node.nodeId,
        },
      ];
    }
    if (operations?.get(operation)?.status !== 'Available') {
      return [
        {
          severity: 'blocking',
          code: 'OPERATION_NOT_AVAILABLE',
          message:
            operation === ''
              ? `${TOOLKIT_HTTP_TYPE_ID} node "${node.nodeId}" has no operation chosen for connector "${connector}". Choose an Available operation.`
              : `${TOOLKIT_HTTP_TYPE_ID} node "${node.nodeId}" names operation "${operation}" of connector "${connector}", which is Planned (described only, cannot run yet) or not in the catalog. Choose an Available operation.`,
          nodeId: node.nodeId,
        },
      ];
    }
    return [];
  }

  /**
   * Checks the required fields of an Available operation other than HttpApi `request`.
   * @param node The node.
   * @returns MISSING_REQUIRED_PROPERTY issues for each required, renderable schema property with no stored value.
   */
  function operationFieldIssues(node: GraphNode): ValidationIssue[] {
    if (!availability || isHttpRequest(node.properties)) return [];
    const { connector, operation } = effectiveOperation(node.properties);
    const info = availability.get(connector)?.get(operation);
    if (!info || info.status !== 'Available') return [];
    return operationFieldsOf(info.inputSchemaJson)
      .fields.filter((f) => f.required && (node.properties[f.name] ?? '').trim() === '')
      .map((f) => ({ severity: 'blocking' as const, code: 'MISSING_REQUIRED_PROPERTY', message: `${TOOLKIT_HTTP_TYPE_ID} node "${node.nodeId}" is missing required property "${f.name}" of operation "${operation}".`, nodeId: node.nodeId }));
  }

  return {
    typeId: TOOLKIT_HTTP_TYPE_ID,
    category: 'action',
    displayName: 'Toolkit Action',
    paletteGroup: 'Actions',
    subLabel: 'Agent Toolkit connector call',
    /** Exposes this type's fixed property schema (the server descriptor's properties) to the property editor and schema validation. */
    getPropertySchema: () => schema,
    /** Exposes the StatusCode/Body this node type produces - see this method's own doc comment on INodeTypeDefinition for why this is authoring-time-only. */
    getOutputSchema: () => outputSchema,
    /** Url, Method and Body apply only to HttpApi `request`; every other property always applies. */
    isPropertyApplicable: (node: GraphNode, key: string) => !HTTP_REQUEST_KEYS.has(key) || isHttpRequest(node.properties),
    /** Refuses a non-Available connector or operation, checks the schema (Url required only for HttpApi `request`), another operation's required fields and the retry policy. */
    validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
      // Url is required by the descriptor, but only HttpApi `request` uses it: relax just that one flag for other operations.
      const effective: JsonSchema = isHttpRequest(node.properties) ? schema : { ...schema, Url: { ...schema.Url, required: false } };
      return [...availabilityIssues(node), ...validateAgainstSchema(node, effective, TOOLKIT_HTTP_TYPE_ID), ...operationFieldIssues(node), ...validateRetryPolicy(node, TOOLKIT_HTTP_TYPE_ID)];
    },
  };
}
