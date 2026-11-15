/**
 * File: toolkitHttpNodeType.test.ts
 * Added 2026-11-15 (build-connector-operations-catalog, Studio half). Validation of the Toolkit Action node against the
 * operations catalog: a connector with no Available operation is refused with CONNECTOR_NOT_AVAILABLE, a Planned or
 * unknown operation with OPERATION_NOT_AVAILABLE; Url is required only for HttpApi `request` (the schema keeps
 * `required: true` for parity with the server descriptor); an Available operation's required schema fields are
 * required; an old HttpApi node with no ConnectorType or key stays valid; and an unknown catalog skips the
 * availability checks.
 */
import { describe, expect, it } from 'vitest';
import type { ConnectorOperation } from '../../../api/IConnectorOperationsClient';
import type { GraphNode, WorkflowGraph } from '../types';
import { buildOperationAvailability } from './operationFields';
import { buildToolkitHttpNodeType } from './toolkitHttpNodeType';

const GRAPH: WorkflowGraph = { startNodeId: 'n', nodes: [], edges: [] };

/** Builds a catalog operation with the fields validation reads. */
function op(connectorType: string, operationKey: string, status: 'Available' | 'Planned', inputSchemaJson = '{}'): ConnectorOperation {
  return { connectorType, operationKey, displayName: operationKey, category: '', description: '', inputSchemaJson, outputSchemaJson: '{}', sideEffect: 'Read', credentialScopeHint: null, risk: 'Normal', status, minConnectorVersion: '1.0.0' };
}

const availability = buildOperationAvailability({
  HttpApi: [op('HttpApi', 'request', 'Available')],
  BrowserAutomation: [op('BrowserAutomation', 'click', 'Planned')],
  Demo: [op('Demo', 'lookup', 'Available', '{"type":"object","required":["recordId"],"properties":{"recordId":{"type":"string"}}}'), op('Demo', 'later', 'Planned')],
});
const withCatalog = buildToolkitHttpNodeType(['HttpApi'], availability);
const withoutCatalog = buildToolkitHttpNodeType(['HttpApi']);

/** A node with the given properties. */
const node = (properties: Record<string, string>): GraphNode => ({ nodeId: 'n', nodeType: 'toolkit.http', properties });
const codes = (n: GraphNode, d = withCatalog) => d.validate(n, GRAPH).map((i) => i.code);

describe('toolkit.http validation against the operations catalog', () => {
  it('accepts HttpApi request with a Url, and an old node with no ConnectorType or key', () => {
    expect(codes(node({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request', Url: 'https://x' }))).toEqual([]);
    expect(codes(node({ Url: 'https://x', Method: 'GET' }))).toEqual([]);
  });

  it('requires Url for HttpApi request, however the operation is named', () => {
    expect(codes(node({}))).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(codes(node({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'request' }))).toEqual(['MISSING_REQUIRED_PROPERTY']);
  });

  it('refuses a connector with no Available operation with CONNECTOR_NOT_AVAILABLE, and does not ask for a Url', () => {
    expect(codes(node({ ConnectorType: 'BrowserAutomation', ConnectorOperationKey: 'click' }))).toEqual(['CONNECTOR_NOT_AVAILABLE']);
    expect(codes(node({ ConnectorType: 'Slack' }))).toEqual(['CONNECTOR_NOT_AVAILABLE']);
    // Validating a non-HttpApi node must not mutate the shared schema.
    expect(withCatalog.getPropertySchema().Url.required).toBe(true);
  });

  it('matches connector and key exactly like the server (ordinal, untrimmed), so near-misses are refused', () => {
    expect(codes(node({ ConnectorOperationKey: ' request ', Url: 'https://x' }))).toContain('OPERATION_NOT_AVAILABLE');
    expect(codes(node({ ConnectorType: 'HttpApi ', Url: 'https://x' }))).toContain('CONNECTOR_NOT_AVAILABLE');
    expect(codes(node({ ConnectorType: ' HttpApi', ConnectorOperationKey: 'request', Url: 'https://x' }))).toContain('CONNECTOR_NOT_AVAILABLE');
    expect(codes(node({ ConnectorType: 'httpapi', Url: 'https://x' }))).toContain('CONNECTOR_NOT_AVAILABLE');
    expect(codes(node({ ConnectorOperationKey: 'Request', Url: 'https://x' }))).toContain('OPERATION_NOT_AVAILABLE');
    expect(withCatalog.getPropertySchema().Url.required).toBe(true);
  });

  it('treats a whitespace-only key or type as blank: HttpApi request is the default', () => {
    expect(codes(node({ ConnectorOperationKey: '   ', Url: 'https://x' }))).toEqual([]);
    expect(codes(node({ ConnectorOperationKey: '   ' }))).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(codes(node({ ConnectorType: '  ', Url: 'https://x' }))).toEqual([]);
  });

  it('refuses a Planned or unknown operation with OPERATION_NOT_AVAILABLE', () => {
    expect(codes(node({ ConnectorType: 'Demo', ConnectorOperationKey: 'later' }))).toEqual(['OPERATION_NOT_AVAILABLE']);
    expect(codes(node({ ConnectorType: 'Demo', ConnectorOperationKey: 'nope' }))).toEqual(['OPERATION_NOT_AVAILABLE']);
    expect(codes(node({ ConnectorType: 'Demo' }))).toEqual(['OPERATION_NOT_AVAILABLE']);
    expect(codes(node({ ConnectorType: 'HttpApi', ConnectorOperationKey: 'other' }))).toEqual(['OPERATION_NOT_AVAILABLE']);
  });

  it('accepts an Available operation without a Url, but requires the operation schema required fields', () => {
    expect(codes(node({ ConnectorType: 'Demo', ConnectorOperationKey: 'lookup' }))).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(codes(node({ ConnectorType: 'Demo', ConnectorOperationKey: 'lookup', recordId: 'r-1' }))).toEqual([]);
  });

  it('skips the availability checks when the catalog is unknown, and still asks for the Url only on HttpApi request', () => {
    expect(codes(node({ ConnectorType: 'BrowserAutomation', ConnectorOperationKey: 'click' }), withoutCatalog)).toEqual([]);
    expect(codes(node({}), withoutCatalog)).toEqual(['MISSING_REQUIRED_PROPERTY']);
  });

  it('keeps Url required in the schema (parity with the server descriptor) and hides Url, Method and Body for other operations', () => {
    expect(withCatalog.getPropertySchema().Url.required).toBe(true);
    const demo = node({ ConnectorType: 'Demo', ConnectorOperationKey: 'lookup' });
    expect(withCatalog.isPropertyApplicable?.(demo, 'Url')).toBe(false);
    expect(withCatalog.isPropertyApplicable?.(demo, 'Method')).toBe(false);
    expect(withCatalog.isPropertyApplicable?.(demo, 'Body')).toBe(false);
    expect(withCatalog.isPropertyApplicable?.(demo, 'ScopeName')).toBe(true);
    expect(withCatalog.isPropertyApplicable?.(node({ Url: 'x' }), 'Url')).toBe(true);
  });
});
