// File: QueryTestedAuditTests.cs
// SE-B09 (project connections part b): the Runner's audit writer maps a query test record to relational.query.tested with a FIXED attribute set (connection, revision, job, requester, the digest of the
// query text, column and row counts, truncated, loginCanWrite) that the audit catalog accepts as registered, and a failed write propagates so the query test service can end the job AUDIT_UNAVAILABLE.
// The catalog is the real one (so an attribute that is not declared would be refused here as it would be in production); the writer is a double that validates through the catalog and keeps the event.

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.RelationalEngine.Application.Usage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>The query test audit event of the Runner.</summary>
public sealed class QueryTestedAuditTests
{
    /// <summary>Test double or helper: validating writer.</summary>
    private sealed class ValidatingWriter : IAuditWriter
    {
        private readonly AuditEventTypeCatalog _catalog;

        /// <summary>Creates the validating writer.</summary>
        public ValidatingWriter(AuditEventTypeCatalog catalog) => _catalog = catalog;

        /// <summary>Gets or sets the fail.</summary>
        public bool Fail { get; set; }

        /// <summary>Gets the written.</summary>
        public List<(AuditEvent Event, AuditValidated Validated)> Written { get; } = new();

        /// <summary>Test helper: append.</summary>
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("audit store down");
            }

            Written.Add((auditEvent, _catalog.Validate(auditEvent)));
            return Task.CompletedTask;
        }
    }

    /// <summary>Creates the static.</summary>
    private static (RelationalRunnerAudit Audit, ValidatingWriter Writer) Build()
    {
        var catalog = new AuditEventTypeCatalog();
        catalog.Register(new RelationalRunnerAuditEventTypes());
        var writer = new ValidatingWriter(catalog);
        var audit = new RelationalRunnerAudit(
            writer, new AuditCallerContextBuilder(new AuditServiceInfo("machine", 1, "agent-runner", "1")), Options.Create(new ServiceAuthOptions { ClientId = "agent-runner" }), NullLogger<RelationalRunnerAudit>.Instance);
        return (audit, writer);
    }

    /// <summary>Test helper: record.</summary>
    private static RelationalUsageRecord Record(string outcome, Guid job, Guid requester) =>
        new(RelationalAuditActions.QueryTested, Guid.NewGuid(), null, null, null, null, requester, null, null, null, null, Guid.NewGuid(), Guid.NewGuid(), 10, true, null, null, 42, null, outcome, job, QueryTextDigest.OfText("any text"), 5, true);

    /// <summary>The event is accepted by the catalog with exactly the fixed attributes, Granted for OK, with the elapsed time and the job as correlation.</summary>
    [Fact]
    public async Task QueryTested_IsWrittenWithTheFixedAttributes()
    {
        var (audit, writer) = Build();
        var job = Guid.NewGuid();
        var requester = Guid.NewGuid();

        await audit.RecordAsync(Record("OK", job, requester), default);

        var (auditEvent, validated) = Assert.Single(writer.Written);
        Assert.Equal((RelationalAuditActions.QueryTested, AuditOutcome.Granted, 42), (auditEvent.EventType, auditEvent.Outcome, auditEvent.DurationMs));
        Assert.Null(auditEvent.ReasonCode);
        Assert.Equal(
            new[] { "columnCount", "connectionId", "jobId", "loginCanWrite", "queryTextSha256", "requestedBy", "revisionId", "rowCount", "truncated" },
            auditEvent.Attributes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(job.ToString("D"), auditEvent.Caller!.CorrelationId);
        Assert.Contains(QueryTextDigest.OfText("any text").Hex, validated.AttributesJson, StringComparison.Ordinal);
        Assert.DoesNotContain("any text", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains(requester.ToString("D"), validated.AttributesJson, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A failed query test is Error with its code as the reason; the record has no field that could carry a value, so none appears.</summary>
    [Fact]
    public async Task QueryTested_Failure_IsErrorWithTheCode()
    {
        var (audit, writer) = Build();

        await audit.RecordAsync(Record("DB_CONVERSION_FAILED", Guid.NewGuid(), Guid.NewGuid()), default);

        var (auditEvent, _) = Assert.Single(writer.Written);
        Assert.Equal((AuditOutcome.Error, "DB_CONVERSION_FAILED"), (auditEvent.Outcome, auditEvent.ReasonCode));
    }

    /// <summary>SE-B09: a failed audit write propagates (required), so the service ends the job AUDIT_UNAVAILABLE and stores no rows.</summary>
    [Fact]
    public async Task FailedWrite_Propagates()
    {
        var (audit, writer) = Build();
        writer.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordAsync(Record("OK", Guid.NewGuid(), Guid.NewGuid()), default));
    }
}
