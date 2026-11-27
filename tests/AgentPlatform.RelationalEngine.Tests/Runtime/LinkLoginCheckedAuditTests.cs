// File: LinkLoginCheckedAuditTests.cs
// build-project-connections-b L2: the Runner's audit writer maps a link login check record to relational.link-login.checked with a FIXED attribute set (connection, revision, link, link revision, job,
// requester, loginCanWrite) that the REAL audit catalog accepts as registered (an undeclared attribute would be refused here as in production), carries nothing that could hold a pair, a login or a
// server, and a failed write propagates so the check service can end the job AUDIT_UNAVAILABLE with no evidence.

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.RelationalEngine.Application.Usage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>The link login check audit event of the Runner.</summary>
public sealed class LinkLoginCheckedAuditTests
{
    /// <summary>Test double or helper: validating writer.</summary>
    private sealed class ValidatingWriter : IAuditWriter
    {
        private readonly AuditEventTypeCatalog _catalog;

        /// <summary>Creates the validating writer.</summary>
        /// <param name="catalog">The catalog events are validated against.</param>
        public ValidatingWriter(AuditEventTypeCatalog catalog) => _catalog = catalog;

        /// <summary>Gets or sets whether the write fails.</summary>
        public bool Fail { get; set; }

        /// <summary>Gets the written events.</summary>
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

    private static (RelationalRunnerAudit Audit, ValidatingWriter Writer) Build()
    {
        var catalog = new AuditEventTypeCatalog();
        catalog.Register(new RelationalRunnerAuditEventTypes());
        var writer = new ValidatingWriter(catalog);
        var audit = new RelationalRunnerAudit(
            writer, new AuditCallerContextBuilder(new AuditServiceInfo("machine", 1, "agent-runner", "1")), Options.Create(new ServiceAuthOptions { ClientId = "agent-runner" }), NullLogger<RelationalRunnerAudit>.Instance);
        return (audit, writer);
    }

    private static RelationalUsageRecord Record(string outcome, Guid job, Guid requester, Guid link, Guid linkRevision, bool? canWrite) =>
        new(RelationalAuditActions.LinkLoginChecked, Guid.NewGuid(), null, null, null, null, requester, null, null, null, null, Guid.NewGuid(), Guid.NewGuid(), null, false, null, null, 17, null, outcome, job, null, null, canWrite, link, linkRevision);

    /// <summary>The event is accepted by the catalog with exactly the fixed attributes, Granted for OK, with the elapsed time and the job as correlation.</summary>
    [Fact]
    public async Task LinkLoginChecked_IsWrittenWithTheFixedAttributes()
    {
        var (audit, writer) = Build();
        var job = Guid.NewGuid();
        var requester = Guid.NewGuid();
        var link = Guid.NewGuid();
        var linkRevision = Guid.NewGuid();

        await audit.RecordAsync(Record("OK", job, requester, link, linkRevision, true), default);

        var (auditEvent, validated) = Assert.Single(writer.Written);
        Assert.Equal((RelationalAuditActions.LinkLoginChecked, AuditOutcome.Granted, 17), (auditEvent.EventType, auditEvent.Outcome, auditEvent.DurationMs));
        Assert.Null(auditEvent.ReasonCode);
        Assert.Equal(
            new[] { "connectionId", "jobId", "linkId", "linkRevisionId", "loginCanWrite", "requestedBy", "revisionId" },
            auditEvent.Attributes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(job.ToString("D"), auditEvent.Caller!.CorrelationId);
        Assert.Contains(linkRevision.ToString("D"), validated.AttributesJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(link.ToString("D"), validated.AttributesJson, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>When the rights were not read (a failed probe, or a check that never connected) loginCanWrite is absent, never a guess.</summary>
    [Fact]
    public async Task LinkLoginChecked_WithNoRightsRead_OmitsLoginCanWrite()
    {
        var (audit, writer) = Build();

        await audit.RecordAsync(Record("LINK_LOGIN_NOT_AVAILABLE", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null), default);

        var (auditEvent, _) = Assert.Single(writer.Written);
        Assert.Equal((AuditOutcome.Error, "LINK_LOGIN_NOT_AVAILABLE"), (auditEvent.Outcome, auditEvent.ReasonCode));
        Assert.DoesNotContain("loginCanWrite", auditEvent.Attributes.Keys);
    }

    /// <summary>A failed audit write propagates (required), so the service ends the job AUDIT_UNAVAILABLE and stores no evidence.</summary>
    [Fact]
    public async Task FailedWrite_Propagates()
    {
        var (audit, writer) = Build();
        writer.Fail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordAsync(Record("OK", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), false), default));
    }
}
