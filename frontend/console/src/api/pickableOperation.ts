/**
 * File: pickableOperation.ts
 * Added 2026-11-18 (build-connector-framework, owner bug). The one rule for which connector operations a person may
 * pick directly. An internal operation (for example HttpApi `definition`, the engine entry behind definition-backed
 * tools) is never offered: not in the Agent Hub operations table, the tool editor, or the Studio Toolkit Action picker.
 * The server flag `isInternal` is primary; the HttpApi/`definition` fallback covers servers that do not send it yet.
 * No I/O, no React.
 */
import type { ConnectorOperation } from './IConnectorOperationsClient';

/** The shape the rule reads (a subset of `ConnectorOperation`, so tests and maps can pass smaller objects). */
type OperationIdentity = Pick<ConnectorOperation, 'connectorType' | 'operationKey'> & { isInternal?: boolean };

/**
 * Tells whether an operation is internal (engine only, never picked directly).
 * @param op The operation.
 * @returns True when the server flags it `isInternal`, or it is HttpApi `definition`.
 */
export function isInternalOperation(op: OperationIdentity): boolean {
  return op.isInternal === true || (op.connectorType === 'HttpApi' && op.operationKey === 'definition');
}

/**
 * Tells whether an operation may be offered for direct picking.
 * @param op The operation.
 * @returns False for internal operations.
 */
export function isPickableOperation(op: OperationIdentity): boolean {
  return !isInternalOperation(op);
}

/**
 * Keeps only the operations a person may pick.
 * @param ops Operations from the catalog (possibly including internal ones).
 * @returns The pickable operations, in order.
 */
export function pickableOperations<T extends OperationIdentity>(ops: readonly T[]): T[] {
  return ops.filter(isPickableOperation);
}
