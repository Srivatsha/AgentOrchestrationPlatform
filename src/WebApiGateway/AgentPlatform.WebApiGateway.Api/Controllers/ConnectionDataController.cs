// File: ConnectionDataController.cs
// HTTP entry points of a relational connection's DATA tab and its query tests (build-project-connections-b D3, D4, slice B3a). No business logic here: every action calls IConnectionDataService or
// IQueryTestService and CatalogControllerBase turns their exceptions into status codes. User principals only (a service principal is refused by the route attribute). Tenant and user come only from
// the validated token; a missing and a foreign id return the same 404. Routes:
//   GET    api/v1/connections/{connectionId}/data-items            the items with statuses; SQL and reads-from only for connectors.manage or connectors.publish (agents.view)
//   POST   api/v1/connections/{connectionId}/queries/check         pure statement check, no database, 60 per user per minute (connectors.manage); NOT audited
//   PUT    api/v1/connections/{connectionId}/data-items/queries    add or replace a query in the Draft (connectors.manage); draft-saved audit, variant "data"
//   POST   api/v1/connections/{connectionId}/data-items/tables     add the ticked tables or views of a Completed Discover job (connectors.manage); same audit
//   DELETE api/v1/connections/{connectionId}/data-items/{key}      remove an item from the Draft (connectors.manage); same audit
//   POST   api/v1/connections/{connectionId}/query-tests           request a query test, 202 { jobId } (connectors.manage); connectors.query.test-requested, written BEFORE the job exists
//   GET    api/v1/connections/{connectionId}/query-tests/{jobId}   read the result (connectors.manage; only the requester); Cache-Control: no-store; connectors.query.test-read (best effort: connection, job, outcome code, row count, expired; never a row or a value; a 404 is the pipeline's Denied row)
// The data saves audit keys and counts only (action, key, keys, keyCount, itemCount): never SQL text, parameter values or rows. No request or response body is logged on these routes.

using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The Data tab of a relational connection and its query tests.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectionDataController : CatalogControllerBase
{
    private readonly IConnectionDataService _data;
    private readonly IQueryTestService _tests;

    /// <summary>Creates the controller.</summary>
    /// <param name="data">The data service.</param>
    /// <param name="tests">The query test service.</param>
    public ConnectionDataController(IConnectionDataService data, IQueryTestService tests)
    {
        _data = data;
        _tests = tests;
    }

    /// <summary>Lists the connection's data items with their statuses. 404 for a missing or foreign connection; 409 NOT_RELATIONAL for another engine.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connections/{connectionId:guid}/data-items")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List(Guid connectionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _data.ListAsync(connectionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Checks a query with the read-only statement validator and the @name finder. Pure: no database is read and nothing is stored. 429 CHECK_RATE_LIMITED above 60 per user per minute.</summary>
    /// <param name="connectionId">The connection id (not read: the check touches no data).</param>
    /// <param name="request">The query text and, optionally, the declared inputs.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [NotAudited("Pure check: the statement validator runs in memory, no database is read and nothing is stored; it is rate limited per user instead.")]
    [HttpPost("api/v1/connections/{connectionId:guid}/queries/check")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Check(Guid connectionId, [FromBody] QueryCheckRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _data.CheckAsync(connectionId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Adds a new query to, or replaces one in, the connection's Draft. A key that is in any approved version is saved under a new key and the old one is removed. 400 QUERY_INVALID or OPERATION_KEY_REUSED; 409 CONNECTION_ARCHIVED or DEFINITION_NOT_OWNED.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The query.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftSaved, Variant = "data")]
    [HttpPut("api/v1/connections/{connectionId:guid}/data-items/queries")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> SaveQuery(Guid connectionId, [FromBody] SaveQueryRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Facts(await _data.SaveQueryAsync(connectionId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Adds the ticked tables or views of a Completed Discover job of this connection to the Draft. Objects already present are left alone; clashing keys get a numeric suffix.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The Discover job and the ticked keys.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftSaved, Variant = "data")]
    [HttpPost("api/v1/connections/{connectionId:guid}/data-items/tables")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> AddTables(Guid connectionId, [FromBody] AddTablesRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Facts(await _data.AddTablesAsync(connectionId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Removes an item from the Draft (it stays usable until the Draft is approved). 400 DATA_ITEM_REQUIRED for the last item.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="key">The operation key.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftSaved, Variant = "data")]
    [HttpDelete("api/v1/connections/{connectionId:guid}/data-items/{key}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Remove(Guid connectionId, string key, CancellationToken cancellationToken) => RunAsync(async () =>
        Facts(await _data.RemoveItemAsync(connectionId, key, cancellationToken).ConfigureAwait(false)));

    /// <summary>Requests a query test on the connection's APPROVED (Active) revision. 202 with the job id; 400 QUERY_INVALID; 409 CONNECTION_NOT_ACTIVE, DEFINITION_NOT_OWNED or CONNECTION_ARCHIVED; 429 QUERY_TEST_RATE_LIMITED; 503 when the audit record cannot be written (no job then).</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The query, its inputs and the test values.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.query.test-requested")]
    [HttpPost("api/v1/connections/{connectionId:guid}/query-tests")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> RequestTest(Guid connectionId, [FromBody] QueryTestRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        NoStore();
        var accepted = await _tests.RequestAsync(connectionId, request, cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connections/{connectionId}/query-tests/{accepted.JobId}", accepted);
    });

    /// <summary>Reads a test result: only the requester sees it; rows only until the result time passes. 404 for anything else. The answer is never cached. A successful read is audited (connectors.query.test-read).</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="jobId">The job id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <remarks>Steps: read the result through the service (a refusal is its 404 and the pipeline writes the Denied row); set the audit facts (outcome code, row count, expired: counts and fixed codes only); answer 200.</remarks>
    [Audited("connectors.query.test-read")]
    [HttpGet("api/v1/connections/{connectionId:guid}/query-tests/{jobId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> GetTest(Guid connectionId, Guid jobId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        NoStore();
        var view = await _tests.GetAsync(connectionId, jobId, cancellationToken).ConfigureAwait(false);
        var facts = HttpContext.AuditFacts().Set("rowCount", view.RowCount).Set("expired", view.Expired);
        if (view.OutcomeCode is { } outcome)
        {
            facts.Set("outcomeCode", outcome);
        }

        return Ok(view);
    });

    /// <summary>Marks the response as never cacheable (a test result holds customer data).</summary>
    private void NoStore() => Response.Headers.CacheControl = "no-store";

    /// <summary>Records the audit facts of a data save (action, keys, counts: never SQL or values) and answers 200.</summary>
    /// <param name="result">The save result.</param>
    /// <returns>200 with the result.</returns>
    /// <remarks>Steps: set the fixed action word, the key (one key) or the dot-joined keys, and the key count as facts of the request's audit record; return the result.</remarks>
    private IActionResult Facts(DataSaveResult result)
    {
        var facts = HttpContext.AuditFacts();
        facts.Set("action", result.Action).Set("keyCount", result.Keys.Count);
        if (result.Keys.Count == 1)
        {
            facts.Set("key", result.Keys[0]);
        }

        if (result.Keys.Count > 0)
        {
            facts.Set("keys", string.Join('.', result.Keys));
        }

        return Ok(result);
    }
}
