// File: notifyWebhookNodeType.ts
// The "notify.webhook" node type: sends a notification by POSTing a JSON message
// ({"title"?, "text", "runId", "nodeId"}) to a webhook URL (Slack / Teams / any incoming-webhook
// receiver). This is the one outbound notification channel the platform really has: the Agent
// Runner (NotificationWebhookNodeExecutor) re-uses the Agent Toolkit's HTTP connector, so the URL is
// still checked by the fixed protections (no host list), credentials still go through the Credential Broker,
// and the connector's timeout/retry/circuit-breaker still apply. No email/SMS channel exists, so none
// is offered. Disclosed limitation: the Toolkit connector sends Content-Type text/plain, so a
// receiver that strictly requires application/json may reject the call.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { CONTINUE_ON_FAILURE_SCHEMA, RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** Must match NotificationWebhookNodeExecutor.NodeType in the Agent Runner. */
export const NOTIFY_WEBHOOK_TYPE_ID = 'notify.webhook';

const schema: JsonSchema = {
  WebhookUrl: {
    type: 'string',
    title: 'Webhook URL',
    required: true,
    role: 'input',
    description: 'https URL of the receiver. Cloud metadata, link-local and platform-internal addresses are always refused when the node runs.',
  },
  Message: { type: 'string', title: 'Message', required: true, role: 'input', bindable: true, description: 'The notification text, sent as the "text" field. Supports bindings such as {{nodes.fetch.output.statusCode}}.' },
  Title: { type: 'string', title: 'Title (optional)', role: 'input', bindable: true },
  ...RETRY_POLICY_SCHEMA,
  ...CONTINUE_ON_FAILURE_SCHEMA,
};

/** What a notify.webhook produces: the receiver's HTTP response (authoring-time documentation only). */
const outputSchema: JsonSchema = {
  statusCode: { type: 'number', title: 'Status code', role: 'output' },
  body: { type: 'string', title: 'Response body', role: 'output' },
};

/** The "notify.webhook" node type definition. */
export const notifyWebhookNodeType: INodeTypeDefinition = {
  typeId: NOTIFY_WEBHOOK_TYPE_ID,
  category: 'action',
  paletteGroup: 'Actions',
  glyph: 'notify',
  displayName: 'Notify (Webhook)',
  subLabel: 'POSTs a message to a webhook',
  /** Exposes WebhookUrl/Message/Title and the retry policy to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /** Documents the receiver's response. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a notification node.
   *
   * Steps:
   * 1. Generic schema check (URL and message required).
   * 2. The URL must parse as an absolute http(s) URL; plain http is allowed through but warned, since
   *    a notification can carry run data.
   * 3. Retry/timeout policy ranges.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, NOTIFY_WEBHOOK_TYPE_ID);

    const url = node.properties['WebhookUrl']?.trim() ?? '';
    if (url !== '') {
      let parsed: URL | null = null;
      try {
        parsed = new URL(url);
      } catch {
        parsed = null;
      }
      if (parsed === null || (parsed.protocol !== 'https:' && parsed.protocol !== 'http:')) {
        issues.push({
          severity: 'blocking',
          code: 'NOTIFY_URL_INVALID',
          message: `Notify node "${node.nodeId}" WebhookUrl must be an absolute http(s) URL.`,
          nodeId: node.nodeId,
        });
      } else if (parsed.protocol === 'http:') {
        issues.push({
          severity: 'warning',
          code: 'NOTIFY_URL_NOT_HTTPS',
          message: `Notify node "${node.nodeId}" sends over plain http; use https so the message is not readable in transit.`,
          nodeId: node.nodeId,
        });
      }
    }

    return [...issues, ...validateRetryPolicy(node, NOTIFY_WEBHOOK_TYPE_ID)];
  },
};
