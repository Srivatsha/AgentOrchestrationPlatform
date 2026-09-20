// File: CredentialBrokerServiceTests.cs
// Covers three of this chunk's Definition-of-Done items directly against
// CredentialBrokerService, using fakes for all three collaborators so each property is
// isolated from whether the real EF-backed readers/backend work (those are covered by
// Integration/CredentialBrokerRealDbIntegrationTests instead):
//   1. "A Deny decision never issues a credential regardless of caller retries - test this
//      explicitly, including a retry-storm scenario."
//   2. "Every issuance and revocation has a corresponding audit row before the caller sees a
//      response" - proven here by asserting the audit logger already holds the entry by the
//      time RequestAsync/RevokeAsync return, not merely that it eventually gets one.
//   3. "TTL defaults to the shortest value covering a typical session, with a hard maximum
//      enforced regardless of what a caller requests."
// Plus the defense-in-depth requirement: a failed backend revocation is logged, not thrown,
// and still produces an audit row.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Unit tests of <see cref="CredentialBrokerService"/> against fakes for all three of its collaborators - see this file's header for exactly which Definition-of-Done items these cover.</summary>
public sealed class CredentialBrokerServiceTests
{
    private static readonly RunId TestRunId = new(Guid.NewGuid());
    private static readonly CredentialScope TestScope = new("Salesforce", "read-only");

    /// <summary>Builds a <see cref="CredentialBrokerService"/> wired against an <see cref="AlwaysDenyPolicyEvaluator"/> and the given fakes.</summary>
    /// <param name="denyEvaluator">The always-deny policy evaluator to use.</param>
    /// <param name="backend">The fake secret backend.</param>
    /// <param name="auditLogger">The fake audit logger.</param>
    /// <param name="policyOptions">TTL policy options, or the type's own defaults if omitted.</param>
    private static CredentialBrokerService BuildBroker(
        AlwaysDenyPolicyEvaluator? denyEvaluator,
        FakeSecretBackend backend,
        FakeAuditLogger auditLogger,
        CredentialBrokerPolicyOptions? policyOptions = null) =>
        new(
            denyEvaluator ?? throw new ArgumentNullException(nameof(denyEvaluator)),
            backend,
            auditLogger,
            policyOptions ?? new CredentialBrokerPolicyOptions(),
            TimeProvider.System,
            NullLogger<CredentialBrokerService>.Instance);

    /// <summary>
    /// The retry-storm scenario: many concurrent RequestAsync calls against a policy evaluator
    /// that always denies must all be refused, and the backend must never be asked to issue -
    /// not once, regardless of how many times the caller "retries."
    /// </summary>
    [Fact]
    public async Task RequestAsync_DenyDecision_NeverIssues_EvenUnderConcurrentRetries()
    {
        var denyEvaluator = new AlwaysDenyPolicyEvaluator();
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var broker = BuildBroker(denyEvaluator, backend, auditLogger);

        const int retryCount = 50;
        var tasks = Enumerable.Range(0, retryCount)
            .Select(_ => Record.ExceptionAsync(() => broker.RequestAsync(new CredentialRequest(TestRunId, TestScope))))
            .ToArray();

        var exceptions = await Task.WhenAll(tasks);

        Assert.All(exceptions, ex => Assert.IsType<CredentialDeniedException>(ex));
        Assert.Equal(retryCount, denyEvaluator.EvaluateCallCount);
        Assert.Equal(0, backend.IssueCallCount);
        Assert.Equal(retryCount, auditLogger.Entries.Count);
        Assert.All(auditLogger.Entries, entry => Assert.Equal("Deny", entry.Decision));
    }

    /// <summary>
    /// Audit-before-response for the Deny path: by the time RequestAsync's exception has been
    /// thrown and caught, the audit row must already be recorded - not "eventually," now.
    /// </summary>
    [Fact]
    public async Task RequestAsync_OnDeny_AuditRowExists_BeforeExceptionPropagates()
    {
        var denyEvaluator = new AlwaysDenyPolicyEvaluator();
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var broker = BuildBroker(denyEvaluator, backend, auditLogger);

        var ex = await Record.ExceptionAsync(() => broker.RequestAsync(new CredentialRequest(TestRunId, TestScope)));

        Assert.IsType<CredentialDeniedException>(ex);
        // The audit write happened synchronously (awaited) inside RequestAsync before the throw
        // reached this line - if RequestAsync's ordering were wrong (throw first, audit later /
        // fire-and-forget), this assertion would be racing that background write instead of
        // observing a guarantee.
        Assert.Single(auditLogger.Entries);
        Assert.Equal("Deny", auditLogger.Entries.Single().Decision);
    }

    /// <summary>TTL policy: no requested TTL falls back to the configured default.</summary>
    [Fact]
    public async Task RequestAsync_NoRequestedTtl_UsesConfiguredDefault()
    {
        var allowEvaluator = new AllowPolicyEvaluator();
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(10), MaxTtl = TimeSpan.FromHours(2) };
        var broker = new CredentialBrokerService(allowEvaluator, backend, auditLogger, options, TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        var lease = await broker.RequestAsync(new CredentialRequest(TestRunId, TestScope));

        var actualTtl = lease.ExpiresAt - lease.IssuedAt;
        Assert.True((actualTtl - options.DefaultTtl).Duration() < TimeSpan.FromSeconds(1), $"Expected TTL near {options.DefaultTtl}, got {actualTtl}.");
    }

    /// <summary>TTL policy: a caller-requested TTL far beyond the hard maximum is clamped down to it.</summary>
    [Fact]
    public async Task RequestAsync_RequestedTtlExceedsMax_IsClampedToConfiguredMax()
    {
        var allowEvaluator = new AllowPolicyEvaluator();
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(10), MaxTtl = TimeSpan.FromHours(1) };
        var broker = new CredentialBrokerService(allowEvaluator, backend, auditLogger, options, TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        var request = new CredentialRequest(TestRunId, TestScope, RequestedTtl: TimeSpan.FromDays(1));
        var lease = await broker.RequestAsync(request);

        var actualTtl = lease.ExpiresAt - lease.IssuedAt;
        Assert.True((actualTtl - options.MaxTtl).Duration() < TimeSpan.FromSeconds(1), $"Expected TTL near {options.MaxTtl}, got {actualTtl}.");
    }

    /// <summary>Defense in depth: a backend revoke failure is swallowed (not thrown) and still produces an audit row.</summary>
    [Fact]
    public async Task RevokeAsync_BackendThrows_DoesNotPropagate_ButStillAudits()
    {
        var allowEvaluator = new AllowPolicyEvaluator();
        var backend = new FakeSecretBackend { RevokeFailure = new InvalidOperationException("simulated backend outage") };
        var auditLogger = new FakeAuditLogger();
        var broker = new CredentialBrokerService(allowEvaluator, backend, auditLogger, new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        var lease = await broker.RequestAsync(new CredentialRequest(TestRunId, TestScope));
        Assert.Single(auditLogger.Entries); // the issuance row, before revoke is attempted

        var ex = await Record.ExceptionAsync(() => broker.RevokeAsync(lease));

        Assert.Null(ex);
        Assert.Equal(1, backend.RevokeCallCount);
        Assert.Equal(2, auditLogger.Entries.Count); // issuance row + revocation row (never an UPDATE of the first - see CredentialAuditEntry.cs)
        Assert.Null(lease.RevokedAt); // the backend call failed, so the in-memory lease itself was never marked revoked (TTL remains the backstop)
    }

    /// <summary>
    /// The one documented exception to audit-before-response (see CredentialBrokerService.cs's
    /// RequestAsync): a RunNotFound Deny cannot be written to security.CredentialAuditLog at
    /// all (its RunId is a real FK to execution.RunHistory, and no such row exists) - this
    /// proves CredentialBrokerService recognizes that specific reason and skips the write,
    /// while still throwing CredentialDeniedException, rather than attempting a write that
    /// would fail with a raw FK-violation exception against the real database.
    /// </summary>
    [Fact]
    public async Task RequestAsync_RunNotFoundDeny_SkipsAuditWrite_ButStillThrows()
    {
        var evaluator = new FixedDecisionPolicyEvaluator(PolicyDecision.Deny(CredentialDenyReason.RunNotFound, "No such run."));
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var broker = new CredentialBrokerService(evaluator, backend, auditLogger, new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(new CredentialRequest(TestRunId, TestScope)));

        Assert.Equal(CredentialDenyReason.RunNotFound, ex.Reason);
        Assert.Empty(auditLogger.Entries);
        Assert.Equal(0, backend.IssueCallCount);
    }

    /// <summary>Every OTHER deny reason still writes a real audit row - the RunNotFound skip above is the only exception.</summary>
    [Fact]
    public async Task RequestAsync_NonRunNotFoundDeny_StillWritesAuditRow()
    {
        var evaluator = new FixedDecisionPolicyEvaluator(PolicyDecision.Deny(CredentialDenyReason.ScopeNotAuthorized, "Not authorized."));
        var backend = new FakeSecretBackend();
        var auditLogger = new FakeAuditLogger();
        var broker = new CredentialBrokerService(evaluator, backend, auditLogger, new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);

        await Assert.ThrowsAsync<CredentialDeniedException>(() => broker.RequestAsync(new CredentialRequest(TestRunId, TestScope)));

        Assert.Single(auditLogger.Entries);
        Assert.Equal("Deny", auditLogger.Entries.Single().Decision);
    }

    /// <summary>A minimal always-Allow IPolicyEvaluator fake, local to this file since only the TTL/audit tests above need it.</summary>
    private sealed class AllowPolicyEvaluator : Application.Interfaces.IPolicyEvaluator
    {
        /// <inheritdoc/>
        public Task<PolicyDecision> EvaluateAsync(CredentialRequest request) =>
            Task.FromResult(PolicyDecision.Allow("Allow fixture."));
    }
}
