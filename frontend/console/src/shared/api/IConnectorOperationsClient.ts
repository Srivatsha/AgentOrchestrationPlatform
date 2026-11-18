/**
 * File: IConnectorOperationsClient.ts
 * Added 2026-11-14 (build-connector-operations-catalog). The Agent Hub's and the tool editor's narrow contract for the
 * connector operations catalog: `GET /api/v1/connectors` (every connector with operation counts and platform
 * features) and `GET /api/v1/connectors/{type}/operations` (one connector's operations with their schemas as JSON
 * text). Read only: the catalog rows are owned by migrations. An operation is `Available` only when the platform has
 * a runtime for it; `Planned` means described only and it can never run. The older `IConnectorCatalogClient`
 * (`/api/v1/connector-catalog`) stays as the Studio palette's seed and the tool editor's connector list.
 */

/** Whether an operation only reads or can change something outside the platform. */
export type OperationSideEffect = 'Read' | 'Write';

/** Risk label of an operation; High is flagged in the UI. */
export type OperationRisk = 'Normal' | 'High';

/** Whether an operation has a runtime (Available) or is described only (Planned). */
export type OperationStatus = 'Available' | 'Planned';

/** One connector with its counts (the Gateway's ConnectorSummaryHttpDto). */
export interface ConnectorSummary {
  connectorType: string;
  displayName: string;
  version: string;
  /** Coarse platform features such as Screenshot, shown as "Platform features". */
  platformFeatures: string[];
  totalOperations: number;
  availableOperations: number;
  plannedOperations: number;
  /** The code family that runs the connector's operations (for example HttpApi, Browser). Read only. */
  engineType: string;
  /** Where the entry came from: Builtin (registered at Runner start), Migration (seeded, Planned) or Definition (reserved). Read only. */
  source: 'Builtin' | 'Migration' | 'Definition';
}

/** One operation of a connector (the Gateway's ConnectorOperationHttpDto). */
export interface ConnectorOperation {
  connectorType: string;
  operationKey: string;
  displayName: string;
  category: string;
  description: string;
  /** JSON Schema text of the arguments. */
  inputSchemaJson: string;
  /** JSON Schema text of the result. */
  outputSchemaJson: string;
  sideEffect: OperationSideEffect;
  /** A hint at the credential scope the operation needs, or null. A name, never a secret. */
  credentialScopeHint: string | null;
  risk: OperationRisk;
  status: OperationStatus;
  minConnectorVersion: string;
  /** True for an engine-only entry (for example HttpApi `definition`) that must never be offered for picking. The server omits these; the Console also filters (see pickableOperation.ts). */
  isInternal?: boolean;
}

/** Read-only operations catalog access. Rejects with an `ApiError` (a 403 has kind `forbidden`, an unknown connector `not-found`). */
export interface IConnectorOperationsClient {
  /** Lists every connector with its operation counts and platform features. */
  listConnectorSummaries(): Promise<ConnectorSummary[]>;

  /** Lists every operation of one connector (all categories and statuses; the screens filter). */
  listOperations(connectorType: string): Promise<ConnectorOperation[]>;
}
