/**
 * File: ConnectorOperationPicker.tsx
 * Added 2026-11-15 (build-connector-operations-catalog, Studio half). The connector -> operation -> fields part of the
 * Toolkit Action node's property editor, driven by the same operations catalog the Agent Hub tool editor uses
 * (`IConnectorOperationsClient`). The author picks a connector, then one of its operations, and sees that operation's
 * own fields: HttpApi `request` keeps the familiar URL, method and body fields (rendered by the caller), and any other
 * Available operation gets a field per simple property of its input schema (string, number, integer, boolean, enum),
 * stored as one node property per schema property, with the schema shown read-only (shared code viewer) when the form
 * cannot render part of it. Planned connectors and operations are listed but disabled with the reason; a Planned choice
 * can never be saved as a working node, and validation refuses it with CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE.
 * Opening a node writes nothing: a stored value is only shown, and only a change by the author writes (so an existing
 * HttpApi node with no operation key is not rewritten). When the catalog cannot be read the stored connector and
 * operation are still shown, with the error, and nothing is blanked.
 */
import type { ChangeEvent } from 'react';
import { useClients } from '../../../clients/ClientProvider';
import type { ConnectorOperation, ConnectorSummary } from '../../../api/IConnectorOperationsClient';
import { pickableOperations } from '../../../api/pickableOperation';
import { ChangesDataBadge, OperationRiskBadge, OperationStatusBadge } from '../../../components/agenthub/OperationBadges';
import { HubLoadNotice } from '../../../components/agenthub/HubParts';
import { prettySchema } from '../../../components/agenthub/operationSchema';
import { useHubLoad } from '../../../components/agenthub/useHubLoad';
import { Alert, CodeBlock } from '../../../components/ui';
import { effectiveOperation, HTTP_API_CONNECTOR, HTTP_REQUEST_OPERATION, operationFieldsOf } from '../../domain/nodeTypes/operationFields';
import type { GraphNode } from '../../domain/types';

/** Why a Planned entry cannot be chosen. */
const PLANNED_NOTE = 'Planned: described only, cannot run yet';

const FIELD_CLASS = 'border border-border rounded-sm px-2 py-1 text-sm bg-surface text-ink';

/** Props for {@link ConnectorOperationPicker}. */
export interface ConnectorOperationPickerProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
}

/**
 * The connector and operation pickers plus the chosen operation's own fields.
 * @param props The node and the property-change callback.
 * @returns The pickers, catalog states, and (for an Available operation other than HttpApi `request`) its generated fields.
 * @remarks
 * Steps:
 * 1. Read which connector and operation the node names (a missing key on HttpApi means `request`).
 * 2. Load the connector list, and the operations of that connector; show loading, 403, error and empty states.
 * 3. Connector choice: Planned connectors (no Available operation) are disabled; choosing one writes `ConnectorType` and resets the operation (`request` for HttpApi, empty otherwise).
 * 4. Operation choice: Planned operations are disabled; choosing one writes `ConnectorOperationKey`.
 * 5. For an Available operation that is not HttpApi `request`, render one field per simple schema property, and the read-only schema when something could not be rendered.
 */
export function ConnectorOperationPicker({ node, onPropertyChange }: ConnectorOperationPickerProps) {
  const { connectorOperationsClient } = useClients();
  const { connector, operation } = effectiveOperation(node.properties);
  const connectors = useHubLoad(() => connectorOperationsClient.listConnectorSummaries(), [connectorOperationsClient]);
  const operations = useHubLoad(() => connectorOperationsClient.listOperations(connector), [connectorOperationsClient, connector]);
  const id = (suffix: string) => `toolkit-${node.nodeId}-${suffix}`;

  const connectorList: ConnectorSummary[] = connectors.state.status === 'ready' ? connectors.state.data : [];
  const operationList: ConnectorOperation[] = operations.state.status === 'ready' ? pickableOperations(operations.state.data) : [];
  const selectedConnector = connectorList.find((c) => c.connectorType === connector);
  const selectedOperation = operationList.find((o) => o.operationKey === operation);
  const connectorPlanned = selectedConnector !== undefined && selectedConnector.availableOperations === 0;
  const anyPlanned = connectorList.some((c) => c.availableOperations === 0) || operationList.some((o) => o.status === 'Planned');
  const catalogReadable = connectors.state.status === 'ready';
  const rendered = selectedOperation && selectedOperation.status === 'Available' && !(connector === HTTP_API_CONNECTOR && operation === HTTP_REQUEST_OPERATION) ? operationFieldsOf(selectedOperation.inputSchemaJson) : null;

  /** Writes a connector choice and resets the operation to that connector's default. */
  const chooseConnector = (type: string) => {
    onPropertyChange('ConnectorType', type);
    onPropertyChange('ConnectorOperationKey', type === HTTP_API_CONNECTOR ? HTTP_REQUEST_OPERATION : '');
  };

  return (
    <div className="flex flex-col gap-3" data-testid="connector-operation-picker">
      <HubLoadNotice loading={connectors.state.status === 'loading'} error={connectors.state.status === 'error' ? connectors.state.error : null} noun="the connector catalog" onRetry={connectors.reload} />
      {connectors.state.status === 'error' && <p className="text-xs text-ink-muted">The stored connector and operation are kept as they are. Fix the catalog problem, then reopen this step to change them.</p>}

      <div className="flex flex-col gap-1">
        <label htmlFor={id('connector')} className="text-xs text-ink-soft">
          Connector
        </label>
        <select
          id={id('connector')}
          className={FIELD_CLASS}
          value={connector}
          disabled={!catalogReadable}
          onChange={(e: ChangeEvent<HTMLSelectElement>) => chooseConnector(e.target.value)}
        >
          {catalogReadable && !selectedConnector && <option value={connector}>{`${connector} (not in the catalog)`}</option>}
          {!catalogReadable && <option value={connector}>{connector}</option>}
          {connectorList.map((c) => {
            const planned = c.availableOperations === 0;
            return (
              <option key={c.connectorType} value={c.connectorType} disabled={planned}>
                {planned ? `${c.displayName} (${c.connectorType}) - ${PLANNED_NOTE}` : `${c.displayName} (${c.connectorType})`}
              </option>
            );
          })}
        </select>
      </div>

      <div className="flex flex-col gap-1">
        <label htmlFor={id('operation')} className="text-xs text-ink-soft">
          Operation
        </label>
        <HubLoadNotice loading={operations.state.status === 'loading' && catalogReadable} error={operations.state.status === 'error' && catalogReadable ? operations.state.error : null} noun="this connector's operations" onRetry={operations.reload} />
        <select
          id={id('operation')}
          className={FIELD_CLASS}
          value={operation}
          disabled={operations.state.status !== 'ready'}
          onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange('ConnectorOperationKey', e.target.value)}
        >
          {operation === '' && <option value="">— choose —</option>}
          {operation !== '' && operations.state.status !== 'ready' && <option value={operation}>{operation}</option>}
          {operations.state.status === 'ready' && operation !== '' && !selectedOperation && <option value={operation}>{`${operation} (not in the catalog)`}</option>}
          {operationList.map((o) => (
            <option key={o.operationKey} value={o.operationKey} disabled={o.status === 'Planned'}>
              {o.status === 'Planned' ? `${o.displayName} (${o.operationKey}) - ${PLANNED_NOTE}` : `${o.displayName} (${o.operationKey})`}
            </option>
          ))}
        </select>
        {operations.state.status === 'ready' && operationList.length === 0 && <p className="text-xs text-ink-muted">This connector has no operations in the catalog.</p>}
        {anyPlanned && <p className="text-xs text-ink-muted">Planned connectors and operations are listed for reference and cannot be chosen: the platform cannot run them yet, and a step that names one is refused. They become selectable when they are Available.</p>}
      </div>

      {connectorPlanned && (
        <Alert tone="warning" title="CONNECTOR_NOT_AVAILABLE">
          This step names connector "{connector}", which has no Available operation. It is described only and cannot run yet. Choose a connector that has an Available operation.
        </Alert>
      )}
      {!connectorPlanned && selectedOperation?.status === 'Planned' && (
        <Alert tone="warning" title="OPERATION_NOT_AVAILABLE">
          This step names operation "{selectedOperation.displayName}", which is Planned: described only, cannot run yet. Choose an Available operation.
        </Alert>
      )}

      {selectedOperation && (
        <div className="flex flex-col gap-1 rounded-sm border border-line bg-surface p-2" data-testid="selected-operation">
          <div className="flex flex-wrap items-center gap-2">
            <span className="text-sm font-medium text-ink">{selectedOperation.displayName}</span>
            <OperationStatusBadge status={selectedOperation.status} />
            <OperationRiskBadge risk={selectedOperation.risk} />
<ChangesDataBadge sideEffect={selectedOperation.sideEffect} />
          </div>
          <p className="text-xs text-ink-soft">{selectedOperation.description}</p>
        </div>
      )}

      {rendered && selectedOperation && (
        <div className="flex flex-col gap-3" data-testid="operation-fields">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-ink-muted">{`${selectedOperation.displayName} fields`}</h3>
          {rendered.fields.map((f) => {
            const fieldId = id(`op-${f.name}`);
            const value = node.properties[f.name] ?? '';
            return (
              <div key={f.name} className="flex flex-col gap-1">
                <label htmlFor={fieldId} className="text-xs text-ink-soft">
                  {f.name}
                  {f.required && <span className="text-danger"> *</span>}
                </label>
                {f.kind === 'enum' || f.kind === 'boolean' ? (
                  <select id={fieldId} className={FIELD_CLASS} value={value} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(f.name, e.target.value)}>
                    <option value="">— choose —</option>
                    {(f.kind === 'boolean' ? ['true', 'false'] : f.enumValues).map((v) => (
                      <option key={v} value={v}>
                        {v}
                      </option>
                    ))}
                  </select>
                ) : (
                  <input id={fieldId} className={FIELD_CLASS} type={f.kind === 'number' ? 'number' : 'text'} value={value} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(f.name, e.target.value)} />
                )}
                {f.description && <p className="text-xs text-ink-muted">{f.description}</p>}
              </div>
            );
          })}
          {(rendered.unsupported.length > 0 || rendered.fields.length === 0) && (
            <div className="flex flex-col gap-1">
              <p className="text-xs text-ink-muted">
                {rendered.unsupported.length > 0 ? `The form cannot render ${rendered.unsupported.join(', ')}. The operation's input schema is shown read-only.` : 'This operation has no simple fields. Its input schema is shown read-only.'}
              </p>
              <CodeBlock code={prettySchema(selectedOperation.inputSchemaJson)} language="json" label={`Input schema of ${selectedOperation.displayName}`} testId="operation-input-schema" maxLines={30} />
            </div>
          )}
        </div>
      )}
    </div>
  );
}
