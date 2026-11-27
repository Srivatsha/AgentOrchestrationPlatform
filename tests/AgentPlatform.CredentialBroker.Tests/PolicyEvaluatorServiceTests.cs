// File: PolicyEvaluatorServiceTests.cs
// Covers component-technical-specification.md §11's Testing checklist item: "Policy evaluator
// tested against fixtures for every Deny reason (run not active, scope not authorized, quota
// exceeded)" - plus the Allow path, plus the fail-closed "missing quota row" edge case that
// isn't explicitly a named Deny reason in the spec but is still fail-closed behavior this
// chunk added deliberately (see ITenantCredentialQuotaReader.cs's header).

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Unit tests of <see cref="PolicyEvaluatorService"/> against fakes for all three read ports - see this file's header for the checklist item these cover.</summary>
public sealed class PolicyEvaluatorServiceTests
{
    private static readonly RunId TestRunId = new(Guid.NewGuid());
    private static readonly TenantId TestTenantId = new(Guid.NewGuid());
    private static readonly WorkflowVersionId TestWorkflowVersionId = new(Guid.NewGuid());
    private static readonly CredentialScope TestScope = new("Salesforce", "read-only");

    /// <summary>Builds the request for the shared run and scope, made by a caller whose token tenant is the run's own tenant unless another is given.</summary>
    /// <param name="callerTenant">The tenant of the caller's token, or null for the run's own tenant.</param>
    private static CredentialRequest Req(TenantId? callerTenant = null) =>
        new(TestRunId, TestScope, new BrokerCaller("agent-runner", callerTenant ?? TestTenantId));

    /// <summary>Tenant binding: a run of tenant A requested with a token for tenant B is denied TenantMismatch, before any status, declaration or quota check.</summary>
    [Fact]
    public async Task EvaluateAsync_RunOfAnotherTenant_DeniesWithTenantMismatch_BeforeAnyOtherCheck()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Running"));
        var scopeReader = new FakeCredentialScopeAuthorizationReader();
        scopeReader.Authorize(TestWorkflowVersionId, TestScope);
        var quotaReader = new FakeTenantCredentialQuotaReader();
        quotaReader.SetStatus(TestTenantId, new TenantCredentialQuotaStatus(MaxLeasesPerHour: 5, CurrentCountInWindow: 0));
        var evaluator = BuildEvaluator(runReader, scopeReader, quotaReader);

        var decision = await evaluator.EvaluateAsync(Req(new TenantId(Guid.NewGuid())));

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.TenantMismatch, decision.DenyReason);
        Assert.DoesNotContain(TestTenantId.ToString(), decision.ReasonText);

        // Even a completed run of another tenant reports the mismatch, not its status: nothing about a foreign run is evaluated or revealed.
        var completed = new FakeRunHistoryReader();
        completed.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Completed"));
        var other = await BuildEvaluator(completed, scopeReader, quotaReader).EvaluateAsync(Req(new TenantId(Guid.NewGuid())));
        Assert.Equal(CredentialDenyReason.TenantMismatch, other.DenyReason);
    }

    /// <summary>Builds a <see cref="PolicyEvaluatorService"/> over the given fake readers and the system clock.</summary>
    /// <param name="runReader">The fake run-history reader.</param>
    /// <param name="scopeReader">The fake scope-authorization reader.</param>
    /// <param name="quotaReader">The fake tenant-quota reader.</param>
    private static PolicyEvaluatorService BuildEvaluator(
        FakeRunHistoryReader runReader, FakeCredentialScopeAuthorizationReader scopeReader, FakeTenantCredentialQuotaReader quotaReader) =>
        BuildEvaluator(runReader, scopeReader, quotaReader, new FakeHostPolicy(), new FakeRunLeaseConnectionReader());

    /// <summary>Builds a <see cref="PolicyEvaluatorService"/> with explicit host-binding fakes (an unbound scope behaves as before allowed hosts existed).</summary>
    /// <param name="runReader">The fake run-history reader.</param>
    /// <param name="scopeReader">The fake scope-authorization reader.</param>
    /// <param name="quotaReader">The fake tenant-quota reader.</param>
    /// <param name="hosts">The fake host policy and binding reader.</param>
    /// <param name="connections">The fake connection reader.</param>
    private static PolicyEvaluatorService BuildEvaluator(
        FakeRunHistoryReader runReader, FakeCredentialScopeAuthorizationReader scopeReader, FakeTenantCredentialQuotaReader quotaReader, FakeHostPolicy hosts, FakeRunLeaseConnectionReader connections) =>
        new(runReader, scopeReader, quotaReader, hosts, hosts, connections, new ProjectLinkPolicy(new FakeProjectConnectionLinkReader(), NullLogger<ProjectLinkPolicy>.Instance), TimeProvider.System, NullLogger<PolicyEvaluatorService>.Instance);

    /// <summary>Deny reason 1a: the RunId does not correspond to any known run at all (distinct from "found but not Running").</summary>
    [Fact]
    public async Task EvaluateAsync_UnknownRun_DeniesWithRunNotFound()
    {
        var evaluator = BuildEvaluator(new FakeRunHistoryReader(), new FakeCredentialScopeAuthorizationReader(), new FakeTenantCredentialQuotaReader());

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.RunNotFound, decision.DenyReason);
    }

    /// <summary>Deny reason 1b: the run exists but is in a terminal, non-Running state.</summary>
    [Fact]
    public async Task EvaluateAsync_CompletedRun_DeniesWithRunNotActive()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Completed"));

        var evaluator = BuildEvaluator(runReader, new FakeCredentialScopeAuthorizationReader(), new FakeTenantCredentialQuotaReader());

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.RunNotActive, decision.DenyReason);
    }

    /// <summary>Deny reason 2: the run is Running, but its workflow version never declared this scope.</summary>
    [Fact]
    public async Task EvaluateAsync_RunningButScopeNotDeclared_DeniesWithScopeNotAuthorized()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Running"));

        var evaluator = BuildEvaluator(runReader, new FakeCredentialScopeAuthorizationReader(), new FakeTenantCredentialQuotaReader());

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.ScopeNotAuthorized, decision.DenyReason);
    }

    /// <summary>Deny reason 3: run active, scope authorized, but the tenant already met its quota.</summary>
    [Fact]
    public async Task EvaluateAsync_QuotaAlreadyMet_DeniesWithQuotaExceeded()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Running"));

        var scopeReader = new FakeCredentialScopeAuthorizationReader();
        scopeReader.Authorize(TestWorkflowVersionId, TestScope);

        var quotaReader = new FakeTenantCredentialQuotaReader();
        quotaReader.SetStatus(TestTenantId, new TenantCredentialQuotaStatus(MaxLeasesPerHour: 5, CurrentCountInWindow: 5));

        var evaluator = BuildEvaluator(runReader, scopeReader, quotaReader);

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.QuotaExceeded, decision.DenyReason);
    }

    /// <summary>Fail-closed edge case: no tenant quota row exists at all - treated as quota exceeded, never "unlimited."</summary>
    [Fact]
    public async Task EvaluateAsync_NoQuotaRowConfigured_DeniesWithQuotaExceeded()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Running"));

        var scopeReader = new FakeCredentialScopeAuthorizationReader();
        scopeReader.Authorize(TestWorkflowVersionId, TestScope);

        // FakeTenantCredentialQuotaReader with nothing registered returns (null, 0) - "no quota configured".
        var evaluator = BuildEvaluator(runReader, scopeReader, new FakeTenantCredentialQuotaReader());

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Deny, decision.Result);
        Assert.Equal(CredentialDenyReason.QuotaExceeded, decision.DenyReason);
    }

    /// <summary>All three checks pass: Allow, with None as the (non-)deny reason.</summary>
    [Fact]
    public async Task EvaluateAsync_AllChecksPass_Allows()
    {
        var runReader = new FakeRunHistoryReader();
        runReader.AddRun(new RunSnapshot(TestRunId, TestTenantId, TestWorkflowVersionId, "Running"));

        var scopeReader = new FakeCredentialScopeAuthorizationReader();
        scopeReader.Authorize(TestWorkflowVersionId, TestScope);

        var quotaReader = new FakeTenantCredentialQuotaReader();
        quotaReader.SetStatus(TestTenantId, new TenantCredentialQuotaStatus(MaxLeasesPerHour: 5, CurrentCountInWindow: 2));

        var evaluator = BuildEvaluator(runReader, scopeReader, quotaReader);

        var decision = await evaluator.EvaluateAsync(Req());

        Assert.Equal(PolicyDecisionResult.Allow, decision.Result);
        Assert.Equal(CredentialDenyReason.None, decision.DenyReason);
        Assert.False(string.IsNullOrWhiteSpace(decision.ReasonText));
    }
}
