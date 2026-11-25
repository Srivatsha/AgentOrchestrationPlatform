/**
 * File: internalOperations.test.tsx
 * Added 2026-11-18 (build-connector-framework, owner bug). An internal operation (flagged `isInternal`, or HttpApi
 * `definition` as the fallback) is never offered for picking: not in the Agent Hub operations table, the tool editor's
 * Operation picker or the Studio Toolkit Action picker; Studio validation refuses a node that names one; a normal
 * operation still appears; and the shared helper's rule holds. The "Connection from a definition" tool mode is covered
 * by its own existing tests, which must keep passing unchanged.
 */
import { render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { ConnectorOperation } from '@/shared/api/IConnectorOperationsClient';
import { isPickableOperation, pickableOperations } from '@/shared/api/pickableOperation';
import { PERMISSIONS } from '@/features/auth/permissions';
import { ClientProvider } from '@/shared/api/ClientProvider';
import { CONNECTOR_SUMMARIES, OP_REQUEST, TOOL_ID, TOOL_SUMMARY, fakeConnectorClient, fakeOperationsClient, fakeToolClient, renderHub, toolVersion } from '@/shared/test/agentHubFixtures';
import { ConnectorOperationPicker } from '@/features/studio/components/PropertyEditor/ConnectorOperationPicker';
import { buildOperationAvailability } from '@/features/studio/domain/nodeTypes/operationFields';
import { buildToolkitHttpNodeType } from '@/features/studio/domain/nodeTypes/toolkitHttpNodeType';
import type { GraphNode, WorkflowGraph } from '@/features/studio/domain/types';
import { ConnectorDetail } from './ConnectorDetail';
import { ToolEditor } from './ToolEditor';

/**
 * Wait options for the first render of a heavy screen (build-test-stability). testing-library's default wait is 1 s, which held on an idle
 * machine and failed when the whole Console suite ran on 4 workers (the first render of the tool editor or the hub loads many modules).
 * The wait only says "give up", never what is asserted, so a generous 15 s bound (under the suite's 30 s test timeout) is safe.
 */
const SLOW = { timeout: 15000 };

/** An operation the server flags internal. */
const OP_FLAGGED: ConnectorOperation = { ...OP_REQUEST, operationKey: 'engine_only', displayName: 'Engine only entry', isInternal: true };
/** The HttpApi definition entry, with no flag (an older server). */
const OP_DEFINITION: ConnectorOperation = { ...OP_REQUEST, operationKey: 'definition', displayName: 'Definition operation', isInternal: undefined };
const ALL_OPS = [OP_REQUEST, OP_FLAGGED, OP_DEFINITION];

/** A client whose HttpApi operations include the internal ones. */
const client = () => fakeOperationsClient({ listOperations: vi.fn().mockResolvedValue(ALL_OPS) });

describe('shared rule', () => {
  it('rejects the flag and the HttpApi definition fallback, keeps normal operations', () => {
    expect(isPickableOperation(OP_REQUEST)).toBe(true);
    expect(isPickableOperation(OP_FLAGGED)).toBe(false);
    expect(isPickableOperation(OP_DEFINITION)).toBe(false);
    expect(isPickableOperation({ connectorType: 'Other', operationKey: 'definition' })).toBe(true);
    expect(pickableOperations(ALL_OPS)).toEqual([OP_REQUEST]);
  });
});

describe('internal operations are never offered', () => {
  it('omits them from the Agent Hub operations table', async () => {
    renderHub(<ConnectorDetail connectorType="HttpApi" onBack={() => {}} />, { codes: [PERMISSIONS.agentsView], clients: { connectorOperationsClient: client() } });
    await screen.findByTestId(`operation-${OP_REQUEST.operationKey}`, {}, SLOW);
    expect(screen.queryByTestId('operation-engine_only')).not.toBeInTheDocument();
    expect(screen.queryByTestId('operation-definition')).not.toBeInTheDocument();
  });

  it('omits them from the tool editor Operation picker', async () => {
    renderHub(<ToolEditor toolId={TOOL_ID} onBack={() => {}} />, {
      codes: [PERMISSIONS.agentsView, PERMISSIONS.toolsManage],
      clients: {
        toolCatalogClient: (() => { const c = fakeToolClient(); c.getTool.mockResolvedValue({ tool: TOOL_SUMMARY, versions: [toolVersion({})] }); return c; })(),
        connectorCatalogClient: fakeConnectorClient({ listConnectors: vi.fn().mockResolvedValue([{ connectorType: 'HttpApi', displayName: 'Generic HTTP/REST API', version: '1.0.0', capabilities: [] }]) }),
        connectorOperationsClient: client(),
      },
    });
    const select = (await screen.findByLabelText('Operation', {}, SLOW)) as HTMLSelectElement;
    await waitFor(() => expect(within(select).getAllByRole('option').length).toBeGreaterThan(0), SLOW);
    expect(within(select).queryByRole('option', { name: /Engine only entry/ })).not.toBeInTheDocument();
    expect(within(select).queryByRole('option', { name: /Definition operation/ })).not.toBeInTheDocument();
    expect(within(select).getAllByRole('option').some((o) => (o as HTMLOptionElement).value === OP_REQUEST.operationKey)).toBe(true);
  });

  it('omits them from the Studio Toolkit Action picker', async () => {
    const node: GraphNode = { nodeId: 'n1', nodeType: 'toolkit.http', properties: { ConnectorType: 'HttpApi', ConnectorOperationKey: 'request', Url: 'https://x' } };
    render(
      <ClientProvider clients={{ connectorOperationsClient: client() }}>
        <ConnectorOperationPicker node={node} onPropertyChange={() => {}} />
      </ClientProvider>,
    );
    const select = (await screen.findByLabelText('Operation', {}, SLOW)) as HTMLSelectElement;
    await waitFor(() => expect(within(select).getAllByRole('option').some((o) => (o as HTMLOptionElement).value === 'request')).toBe(true), SLOW);
    expect(within(select).queryByRole('option', { name: /Engine only entry/ })).not.toBeInTheDocument();
    expect(within(select).queryByRole('option', { name: /Definition operation/ })).not.toBeInTheDocument();
    expect(CONNECTOR_SUMMARIES.length).toBeGreaterThan(0);
  });
});

describe('Studio validation of internal operations', () => {
  const graph: WorkflowGraph = { startNodeId: 'n', nodes: [], edges: [] };
  const availability = buildOperationAvailability({ HttpApi: ALL_OPS });
  const definition = buildToolkitHttpNodeType(['HttpApi'], availability);
  const codes = (props: Record<string, string>) => definition.validate({ nodeId: 'n', nodeType: 'toolkit.http', properties: props }, graph).map((i) => i.code);

  it('flags a node naming a flagged or definition operation, and still accepts request', () => {
    expect(codes({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'engine_only' })).toContain('OPERATION_NOT_AVAILABLE');
    expect(codes({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'definition' })).toContain('OPERATION_NOT_AVAILABLE');
    expect(codes({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request', Url: 'https://x' })).toEqual([]);
  });

  it('flags definition even when the server no longer returns it', () => {
    const without = buildToolkitHttpNodeType(['HttpApi'], buildOperationAvailability({ HttpApi: [OP_REQUEST] }));
    const issues = without.validate({ nodeId: 'n', nodeType: 'toolkit.http', properties: { ConnectorType: 'HttpApi', ConnectorOperationKey: 'definition' } }, graph);
    expect(issues.map((i) => i.code)).toContain('OPERATION_NOT_AVAILABLE');
    expect(issues.some((i) => /internal/.test(i.message))).toBe(true);
  });
});
