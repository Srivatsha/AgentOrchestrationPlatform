/**
 * File: IAgentTemplateClient.ts
 * Added 2026-11-19 (build-starter-agents). The Console's view of the platform-shipped agent templates the Gateway exposes at
 * `/api/v1/agent-templates`: list, preview and "use" (copy into the tenant as a Draft agent). Using a template never
 * publishes anything; the response lists the tools created or reused and the steps still to do. Nothing here carries a secret.
 * Updated 2026-11-25 (build-starter-agents phase 2): connection tools on the summary, the example input on the detail, and the
 * connection ids and Credential asset NAME on the use input.
 */

/** What a template needs from the caller's connections (phase 2); null on the model-only templates. Names no connection. */
export interface AgentTemplateConnectionTools {
  /** The engine every chosen connection must belong to: `Relational` or `Browser`. */
  engine: string;
  minConnections: number;
  maxConnections: number;
  /** True when every read operation of each connection becomes a tool. */
  allRead: boolean;
  operations: string[];
  /** True when the caller may name a Credential asset (adds the secure sign-in tools). */
  secureTextOptional: boolean;
}

/** One template as the gallery lists it. */
export interface AgentTemplateSummary {
  templateId: string;
  templateVersion: number;
  name: string;
  description: string;
  category: string;
  /** `Planned` until every engine the template needs is registered. */
  status: 'Available' | 'Planned';
  requiredEngines: string[];
  /** The engines that are not registered yet (non-empty only when Planned). */
  missingEngines: string[];
  toolNames: string[];
  /** Input and output fields as `prop: type`; a trailing `*` marks a required property. */
  inputSummary: string[];
  outputSummary: string[];
  /** Null for the model-only templates. */
  connectionTools?: AgentTemplateConnectionTools | null;
}

/** The tool-call and loop limits a template ships with. */
export interface AgentTemplateLimits {
  maxIterations: number;
  maxContextTokens: number;
  maxToolCallsPerResponse: number;
  maxToolCallsPerNode: number;
}

/** One starter tool a template declares. */
export interface AgentTemplateTool {
  toolName: string;
  connectorType: string;
  operationKey: string;
  sideEffect: string;
  description: string;
  inputSchemaJson: string;
}

/** One template in full, for the preview. */
export interface AgentTemplateDetail {
  summary: AgentTemplateSummary;
  purpose: string;
  instructions: string;
  inputSchemaJson: string;
  /** Null while the template is Planned. */
  outputSchemaJson: string | null;
  limits: AgentTemplateLimits;
  suggestedModelAlias: string | null;
  tools: AgentTemplateTool[];
  /** A worked example of the input as JSON text, or null. */
  exampleInputJson?: string | null;
}

/** What "Use template" may send; every field is optional on the server. */
export interface UseAgentTemplateInput {
  name?: string;
  projectId?: string | null;
  modelAlias?: string;
  maxIterations?: number;
  maxContextTokens?: number;
  maxToolCallsPerResponse?: number;
  maxToolCallsPerNode?: number;
  /** Approved connections to build tools from (connection templates only). */
  connectionIds?: string[];
  /** A Credential asset NAME, never a value (Web Navigator only). */
  credentialAsset?: string;
}

/** What happened to one of the template's tools. */
export interface UsedTemplateTool {
  toolName: string;
  toolId: string | null;
  toolVersionId: string | null;
  /** The connection the tool was built from; absent for model-only templates. */
  connectionId?: string | null;
  outcome: 'Created' | 'Reused' | 'NotCreated';
  pinned: boolean;
}

/** The result of "Use template". */
export interface UseAgentTemplateResult {
  agentId: string;
  draftVersionId: string;
  templateId: string;
  templateVersion: number;
  tools: UsedTemplateTool[];
  nextSteps: string[];
}

/** Reads templates and copies one into the tenant. Implementations throw `ApiError` on a non-2xx response. */
export interface IAgentTemplateClient {
  /** Lists every shipped template with its status. */
  listTemplates(): Promise<AgentTemplateSummary[]>;
  /** Reads one template in full. */
  getTemplate(templateId: string): Promise<AgentTemplateDetail>;
  /** Copies a template into the tenant as a Draft agent. Never publishes. */
  useTemplate(templateId: string, input: UseAgentTemplateInput): Promise<UseAgentTemplateResult>;
}
