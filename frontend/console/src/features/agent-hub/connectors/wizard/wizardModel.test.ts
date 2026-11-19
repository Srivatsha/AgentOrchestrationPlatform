/**
 * File: wizardModel.test.ts
 * Added 2026-11-19 (build-connection-wizard). Unit tests of the wizard's pure logic: the schema-driven form checks, the
 * save body (well-known fields, other fields into parameters, the auth block only with a credential, manifest versus
 * operations), the test kind, the exact design sentences, the proposal reader, operation keys and rules, imported manifest
 * reading and filtering, the base URL check and the import outcome wording.
 */
import { describe, expect, it } from 'vitest';
import { REST_CARD, SQL_CARD } from '@/shared/test/connectionWizardFixtures';
import { connectionTest } from '@/shared/test/connectorFrameworkFixtures';
import { submissionView } from '@/shared/test/connectionWizardFixtures';
import {
  DEFAULT_AUTH,
  contributorLabels,
  credentialSentence,
  describeImportOutcome,
  hostNotAllowedMessage,
  initialValues,
  isUnderBase,
  keepManifestOperations,
  manifestOperationRows,
  noAllowedHostsWarning,
  operationKeyFor,
  parseProposal,
  proposalToOperation,
  testRequestFor,
  toSaveInput,
  validateDetails,
  validateOperations,
} from './wizardModel';

const REST_FIELDS = REST_CARD.formSchema!.fields;

describe('wizardModel', () => {
  it('starts the form from the schema defaults', () => {
    expect(initialValues(REST_FIELDS)).toMatchObject({ name: '', maxRecords: '1000' });
    expect(initialValues(SQL_CARD.formSchema!.fields).encryptMode).toBe('Mandatory');
  });

  it('checks required, address, integer and select fields', () => {
    expect(validateDetails(REST_FIELDS, { ...initialValues(REST_FIELDS), name: 'x', baseUrl: 'https://a.example.com' })).toEqual({});
    expect(validateDetails(REST_FIELDS, initialValues(REST_FIELDS))).toMatchObject({ name: 'Name is required.', baseUrl: 'Base URL is required.' });
    expect(validateDetails(REST_FIELDS, { name: 'x', baseUrl: 'ftp://a.example.com' }).baseUrl).toMatch(/https/);
    expect(validateDetails(REST_FIELDS, { name: 'x', baseUrl: 'https://a.example.com', maxRecords: '5000' }).maxRecords).toMatch(/1,000 or less/);
    expect(validateDetails(REST_FIELDS, { name: 'x', baseUrl: 'https://a.example.com', maxRecords: '1.5' }).maxRecords).toMatch(/whole number/);
    expect(validateDetails(SQL_CARD.formSchema!.fields, { name: 'x', server: 's', port: '1433', database: 'd', encryptMode: 'Nope' }, SQL_CARD).encryptMode).toMatch(/one of the listed/);
  });

  it('builds the save body: names only, auth with a credential, operations not manifest', () => {
    const body = toSaveInput(REST_CARD, { name: ' Orders ', description: '', baseUrl: 'https://a.example.com/v1', scope: 'orders-read', maxRecords: '250', testPath: '/health' }, DEFAULT_AUTH, [], null);
    expect(body).toEqual({
      typeKey: 'rest-api',
      name: 'Orders',
      description: '',
      baseUrl: 'https://a.example.com/v1',
      credentialTargetType: 'HttpApi',
      credentialScopeName: 'orders-read',
      maxRecordsPerCall: 250,
      parameters: {},
      auth: { type: 'bearer' },
      operations: [],
    });
  });

  it('sends an apiKey header, no auth without a credential, and a manifest instead of operations', () => {
    const withKey = toSaveInput(REST_CARD, { name: 'a', baseUrl: 'https://a.example.com', scope: 's1' }, { type: 'apiKey', headerName: ' X-Key ' }, [], null);
    expect(withKey.auth).toEqual({ type: 'apiKey', placement: 'header', name: 'X-Key' });
    const open = toSaveInput(REST_CARD, { name: 'a', baseUrl: 'https://a.example.com', scope: '' }, DEFAULT_AUTH, [], '{"manifestVersion":1}');
    expect(open.auth).toBeUndefined();
    expect(open.credentialScopeName).toBeNull();
    expect(open.manifest).toEqual({ manifestVersion: 1 });
    expect(open.operations).toBeUndefined();
  });

  it('maps a SQL Server form through its adapter: details only on the first save, no HTTP members', () => {
    const values = { ...initialValues(SQL_CARD.formSchema!.fields), name: ' Lab ', description: 'Orders', server: ' db.example.com ', database: 'orders', scope: 'orders-sql' };
    const body = toSaveInput(SQL_CARD, values, DEFAULT_AUTH, [], null);
    expect(body).toEqual({
      typeKey: 'sql-server',
      name: 'Lab',
      description: 'Orders',
      credentialTargetType: 'Relational',
      credentialScopeName: 'orders-sql',
      relational: { server: 'db.example.com', port: 1433, database: 'orders', encryptMode: 'Mandatory', trustServerCertificate: false, readIntent: true, costGuardMode: 'Default', costGuardLimit: null },
    });
    for (const k of ['baseUrl', 'parameters', 'operations', 'manifest', 'discovery', 'auth']) expect(body).not.toHaveProperty(k);
  });

  it('adds the discovery (job and ticked keys) to the save after Discover, and only when something is ticked', () => {
    const values = { ...initialValues(SQL_CARD.formSchema!.fields), name: 'Lab', server: 'db', database: 'orders' };
    expect(toSaveInput(SQL_CARD, values, DEFAULT_AUTH, [], null, { jobId: 'rj-2', keys: ['read_orders', 'read_v_open'] }).discovery).toEqual({ jobId: 'rj-2', keys: ['read_orders', 'read_v_open'] });
    expect(toSaveInput(SQL_CARD, values, DEFAULT_AUTH, [], null, { jobId: 'rj-2', keys: [] })).not.toHaveProperty('discovery');
  });

  it('sends the cost limit only for Custom, and checks it', () => {
    const base = { ...initialValues(SQL_CARD.formSchema!.fields), name: 'Lab', server: 'db', database: 'orders' };
    expect(toSaveInput(SQL_CARD, { ...base, costGuardMode: 'Off', costGuardLimit: '50' }, DEFAULT_AUTH, [], null).relational?.costGuardLimit).toBeNull();
    expect(toSaveInput(SQL_CARD, { ...base, costGuardMode: 'Custom', costGuardLimit: '50' }, DEFAULT_AUTH, [], null).relational).toMatchObject({ costGuardMode: 'Custom', costGuardLimit: 50 });
    expect(validateDetails(SQL_CARD.formSchema!.fields, { ...base, costGuardMode: 'Custom', costGuardLimit: '' }, SQL_CARD).costGuardLimit).toMatch(/1 to 10,000/);
    expect(validateDetails(SQL_CARD.formSchema!.fields, { ...base, costGuardMode: 'Custom', costGuardLimit: '10001' }, SQL_CARD).costGuardLimit).toMatch(/1 to 10,000/);
    expect(validateDetails(SQL_CARD.formSchema!.fields, { ...base, costGuardMode: 'Default', costGuardLimit: 'abc' }, SQL_CARD)).toEqual({});
    expect(validateDetails(SQL_CARD.formSchema!.fields, { ...base, port: '70000' }, SQL_CARD).port).toMatch(/65535/);
  });

  it('chooses a test request when the form has a test path, else reachability', () => {
    expect(testRequestFor(REST_CARD, { testPath: ' /health ' }, 'r1')).toEqual({ revisionId: 'r1', kind: 'testRequest', method: 'GET', path: '/health' });
    expect(testRequestFor(REST_CARD, {}, 'r1')).toEqual({ revisionId: 'r1', kind: 'reachability' });
  });

  it('words the credential sentences exactly as designed', () => {
    expect(hostNotAllowedMessage('orders-read')).toBe('This host is not allowed for credential orders-read; ask an Admin to allow it.');
    expect(hostNotAllowedMessage('orders-read', true)).toBe('This host is not allowed for credential orders-read; ask an Admin to allow it. No allowed hosts are set for this credential yet.');
    expect(noAllowedHostsWarning('k')).toBe('No allowed hosts are set for credential k. Active connections still receive it on any permitted host; Draft tests run without it. Ask an Admin to set allowed hosts.');
    expect(credentialSentence(connectionTest({ credentialMode: 'NotNeeded' }), 's')).toBeNull();
    expect(credentialSentence(connectionTest({ credentialMode: 'HostNotAllowed', credentialMessage: 'server text' }), 's')).toBe('server text');
  });

  it('reads a proposal and turns it into an operation', () => {
    const p = parseProposal(JSON.stringify({ method: 'GET', path: '/orders/{p1}', pathParameters: [{ name: 'p1', type: 'integer' }], queryParameters: [{ name: 'page', type: 'integer' }], responseSchema: { type: 'object' } }));
    expect(p).toMatchObject({ method: 'GET', path: '/orders/{p1}', hasResponseShape: true });
    const op = proposalToOperation(p!);
    expect(op.key).toBe('get_orders_p1');
    expect(op.parameters).toEqual([{ name: 'p1', in: 'path', type: 'integer', required: true }, { name: 'page', in: 'query', type: 'integer', required: false }]);
    expect(parseProposal(null)).toBeNull();
    expect(parseProposal('not json')).toBeNull();
    expect(parseProposal('{"method":"GET"}')).toBeNull();
  });

  it('makes valid keys from paths', () => {
    expect(operationKeyFor('GET', '/')).toBe('get_root');
    expect(operationKeyFor('HEAD', '/v1/Orders-List')).toBe('head_v1_orders_list');
    expect(operationKeyFor('GET', '/' + 'a'.repeat(100)).length).toBeLessThanOrEqual(64);
  });

  it('checks operations: key, repeat, method, path, name', () => {
    const good = { key: 'list_orders', displayName: 'List', method: 'GET', path: '/orders', source: 'manual' as const };
    expect(validateOperations([good])).toEqual([]);
    expect(validateOperations([{ ...good, key: 'Bad' }])[0]).toMatch(/not a valid key/);
    expect(validateOperations([good, good])).toContain('The key "list_orders" is used twice.');
    expect(validateOperations([{ ...good, method: 'POST' }])[0]).toMatch(/only GET and HEAD/);
    expect(validateOperations([{ ...good, path: 'orders' }])[0]).toMatch(/must start with \//);
    expect(validateOperations([{ ...good, displayName: ' ' }])[0]).toMatch(/give it a name/);
  });

  it('reads and filters the operations of an imported manifest', () => {
    const text = JSON.stringify({ manifestVersion: 1, operations: [{ key: 'a', displayName: 'A', http: { method: 'GET', path: '/a' } }, { key: 'b', http: { method: 'HEAD', path: '/b' } }] });
    expect(manifestOperationRows(text)).toEqual([{ key: 'a', displayName: 'A', method: 'GET', path: '/a', kind: '', object: '' }, { key: 'b', displayName: 'b', method: 'HEAD', path: '/b', kind: '', object: '' }]);
    const sql = JSON.stringify({ manifestVersion: 1, operations: [{ key: 'read_orders', displayName: 'Read orders', kind: 'readTable', object: { schema: 'dbo', name: 'orders' } }] });
    expect(manifestOperationRows(sql)[0]).toMatchObject({ key: 'read_orders', kind: 'readTable', object: 'dbo.orders' });
    expect(JSON.parse(keepManifestOperations(text, new Set(['b']))).operations).toHaveLength(1);
    expect(manifestOperationRows('nope')).toEqual([]);
  });

  it('checks a sample URL sits under the base URL', () => {
    expect(isUnderBase('https://a.example.com/v1', 'https://a.example.com/v1/orders?x=1')).toBe(true);
    expect(isUnderBase('https://a.example.com/v1/', 'https://a.example.com/v1')).toBe(true);
    expect(isUnderBase('https://a.example.com/v1', 'https://a.example.com/v10/orders')).toBe(false);
    expect(isUnderBase('https://a.example.com/v1', 'https://b.example.com/v1/orders')).toBe(false);
    expect(isUnderBase('https://a.example.com:8443/v1', 'https://a.example.com/v1/orders')).toBe(false);
    expect(isUnderBase('x', 'y')).toBe(false);
  });

  it('words import outcome codes', () => {
    expect(describeImportOutcome('IMPORT_TOO_LARGE')).toMatch(/2 MiB/);
    expect(describeImportOutcome('HOST_NOT_ALLOWED')).toMatch(/allowed list/);
    expect(describeImportOutcome('SOMETHING_ELSE')).toMatch(/could not read a spec/);
    expect(describeImportOutcome(null)).toMatch(/could not read a spec/);
  });

  it('contributorLabels: shows names, the short id only for "Unknown user" or a shared name, and marks the submitter', () => {
    const labels = contributorLabels(submissionView());
    expect(labels.map((l) => [l.name, l.showId, l.submitted])).toEqual([
      ['Asha Rao', false, true],
      ['Unknown user', true, false],
    ]);
    const shared = contributorLabels(submissionView({ contributorNames: [{ userId: 'aaaaaaaa-1', displayName: 'Sam Lee' }, { userId: 'bbbbbbbb-2', displayName: 'Sam Lee' }, { userId: 'cccccccc-3', displayName: 'Ana Gil' }] }));
    expect(shared.map((l) => l.showId)).toEqual([true, true, false]);
    expect(shared[0].shortId).toBe('aaaaaaaa');
  });

  it('contributorLabels: an older server without names falls back to the short ids', () => {
    const labels = contributorLabels(submissionView({ contributorNames: undefined, submitterName: undefined }));
    expect(labels.map((l) => l.name)).toEqual(['u1000000', 'u2000000']);
    expect(labels.every((l) => !l.showId)).toBe(true);
  });

});
