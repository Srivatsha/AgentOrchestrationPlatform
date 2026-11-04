// File: toolkitHttpNodeType.ts
// The "toolkit.http" node type - the one Toolkit action node type the real Agent Runner executes
// (AgentPlatform.AgentRunner.Infrastructure.NodeExecutors.ToolkitActionNodeExecutor.NodeType), and
// the exact node type the atlas §02 sample graph and WorkflowReplayTests both use for every real
// toolkit call. This is also where Deliverable 1's "seeded from connectors.ConnectorRegistry via
// the Web API" requirement actually lands: ToolkitActionNodeOptions.FromProperties (the real C#
// options parser) reads a per-node "ConnectorType" property (default "HttpApi") to pick which
// Toolkit connector handles the call - so the palette doesn't need one node type per connector,
// it needs ONE real node type whose ConnectorType field's enum is populated from the real catalog
// (see buildToolkitHttpNodeType's own parameter) rather than a hardcoded node list.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** The real, replay-proven node type id - must match ToolkitActionNodeExecutor.NodeType exactly. */
export const TOOLKIT_HTTP_TYPE_ID = 'toolkit.http';

/**
 * Builds the "toolkit.http" node type definition, with its ConnectorType property's enum seeded
 * from the real connector catalog.
 *
 * Steps:
 * 1. If no catalog has loaded yet (empty array - e.g. the connector-catalog fetch hasn't resolved
 *    or failed), the ConnectorType field's enumValues stays empty, which schemaValidation.ts's own
 *    "an empty allow-list means not-yet-known" rule treats as unconstrained rather than rejecting
 *    every value - the palette must not hard-fail just because the catalog hasn't arrived yet.
 * 2. Otherwise, the enum is exactly the real catalog's connector type keys - never a hardcoded
 *    list (component-technical-specification.md §2 Deliverable 1 / Architect decision (3)).
 */
export function buildToolkitHttpNodeType(catalogConnectorTypes: readonly string[]): INodeTypeDefinition {
  const schema: JsonSchema = {
    Url: { type: 'string', title: 'URL', required: true, role: 'input', bindable: true, description: 'Absolute target URL, checked against the outbound allowlist by the real connector.' },
    Body: { type: 'string', title: 'Request body (optional)', role: 'input', bindable: true },
    Method: { type: 'enum', title: 'HTTP Method', default: 'GET', role: 'config', enumValues: ['GET', 'POST', 'PUT', 'PATCH', 'DELETE'] },
    ConnectorType: {
      type: 'enum',
      title: 'Connector',
      default: 'HttpApi',
      role: 'config',
      enumValues: catalogConnectorTypes,
      description: 'Which real Agent Toolkit connector handles this call - populated from the real connector catalog.',
    },
    ScopeName: { type: 'string', title: 'Credential scope', default: 'invoke', role: 'config', credentialScope: true, description: 'Which credential scope the Credential Broker checks out for this call. Pick a Credential asset to fill this in; the secret itself is never visible here or in any value.' },
    ...RETRY_POLICY_SCHEMA,
  };

  /** What a toolkit.http node produces when it runs - authoring-time documentation only, see getOutputSchema's own doc comment on INodeTypeDefinition. */
  const outputSchema: JsonSchema = {
    // Exact runtime names (HttpApiConnector emits {statusCode, body}); body is JSON text, so deeper paths like body.rate also work.
    statusCode: { type: 'number', title: 'Status code', role: 'output' },
    body: { type: 'string', title: 'Response body', role: 'output' },
  };

  return {
    typeId: TOOLKIT_HTTP_TYPE_ID,
    category: 'action',
    displayName: 'Toolkit Action',
    paletteGroup: 'Actions',
    subLabel: 'Agent Toolkit connector call',
    /** Exposes this type's fixed property schema (Url/Method/Body/ConnectorType/ScopeName, with ConnectorType's enum seeded from the real catalog above) to the property editor and schema validation. */
    getPropertySchema: () => schema,
    /** Exposes the StatusCode/Body this node type produces - see this method's own doc comment on INodeTypeDefinition for why this is authoring-time-only. */
    getOutputSchema: () => outputSchema,
    /** Delegates entirely to schemaValidation.ts's generic property-schema check - a toolkit.http node has no graph-shape constraint of its own (unlike a decision's outgoing-edge rule or a terminal's no-outgoing-edge rule): any URL/method/connector combination is equally valid regardless of where the node sits in the graph. */
    validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
      return [...validateAgainstSchema(node, schema, TOOLKIT_HTTP_TYPE_ID), ...validateRetryPolicy(node, TOOLKIT_HTTP_TYPE_ID)];
    },
  };
}
