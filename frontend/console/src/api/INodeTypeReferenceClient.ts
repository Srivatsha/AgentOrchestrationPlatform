/**
 * File: INodeTypeReferenceClient.ts
 * Added 2026-11-14 (build-connector-operations-catalog). The narrow contract for the node type reference:
 * `GET /api/v1/node-types`, the server's descriptor list (one per node type the Runner executes), built from the
 * Runner's `NodeTypeDescriptorCatalog`. Both Agent Hub's Node types tab and Workflow Studio's reference read it
 * through this client, never through the Studio registry, so there is one source of truth. Read only: node types
 * are extended by code, never at run time.
 */

/** One property a node reads (the server's NodePropertyDescriptor). */
export interface NodePropertyInfo {
  name: string;
  /** "string", "number" or "enum". */
  type: string;
  required: boolean;
  bindable: boolean;
  /** "input" (per-run data) or "config" (authored once). */
  role: string;
  description: string;
  defaultValue: string | null;
  allowedValues: string[] | null;
  /** False means the Runner reads the property but Studio's editor does not offer it yet. */
  editableInStudio: boolean;
}

/** One output field of a node. */
export interface NodeOutputInfo {
  name: string;
  type: string;
  description: string;
}

/** Retry and failure behaviour of a node. */
export interface NodeBehaviourInfo {
  retrySupported: boolean;
  retry: string;
  failure: string;
}

/** One limit that bounds a node. */
export interface NodeLimitInfo {
  name: string;
  value: string;
  description: string;
}

/** A worked example: the Properties bag of a typical node. */
export interface NodeExampleInfo {
  title: string;
  properties: Record<string, string>;
}

/** Everything the reference shows about one node type (the server's NodeTypeDescriptor). */
export interface NodeTypeDescriptor {
  key: string;
  displayName: string;
  /** action, decision, human or control. */
  category: string;
  /** Palette group: Actions, Logic, Human or Flow control. */
  group: string;
  description: string;
  /** "Activity" or "Orchestration". */
  executionModel: string;
  properties: NodePropertyInfo[];
  outputs: NodeOutputInfo[];
  behaviour: NodeBehaviourInfo;
  limits: NodeLimitInfo[];
  example: NodeExampleInfo;
}

/** Read-only node type reference access. Rejects with an `ApiError` (a 403 has kind `forbidden`). */
export interface INodeTypeReferenceClient {
  /** Lists every node type descriptor in palette order. */
  listNodeTypes(): Promise<NodeTypeDescriptor[]>;
}
