// File: ConnectionWizardConcurrencyTests.cs
// REAL concurrency tests of the connection wizard's approval machinery (revision cycle 1, finding QA-A02), over the real services, the real SQL stores and the real triggers. Every race
// starts its callers behind a start gate (a TaskCompletionSource that is completed only after every task is parked on it), so they reach the store at the same moment, and every race runs
// on FRESH rows 20 times. Properties:
//   * (a) two approvers approving the same submission: exactly one wins, the other gets 409 SUBMISSION_NOT_PENDING or SUBMISSION_STALE, the version is published exactly once, and the
//     audit trail holds the winner's Granted record plus the loser's Granted-then-Error pair (the Granted record is written before the lock, so a loser over-records, never under-records);
//   * (b) approve versus a concurrent wizard save: either the approval wins and publishes the content the approver SAW (the recorded hashes), or the save wins and the approval is 409
//     SUBMISSION_STALE; unseen content is never published;
//   * (c) two concurrent submits: exactly one 409 SUBMISSION_ALREADY_PENDING and one Pending row;
//   * burst rate limits: a burst of test requests and a burst of import requests never exceed their per-tenant limits (the count and the insert are one step under an applock);
//   * a SqlException from the contributor triggers (50494, 50495) after the Granted pre-audit also writes an Error follow-up (QA-A03).

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Gated, repeated races of submit, approve and save, and burst limits.</summary>
public sealed class ConnectionWizardConcurrencyTests : SettingsTenantTests
{
    private const int Iterations = 20;

    /// <summary>Runs the calls on separate tasks released together by a start gate; returns each call's exception (null when it succeeded).</summary>
    private static async Task<Exception?[]> RaceAsync(params Func<Task>[] calls)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var parked = 0;
        var tasks = calls.Select(call => Task.Run(async () =>
        {
            Interlocked.Increment(ref parked);
            await gate.Task.ConfigureAwait(false);
            try
            {
                await call().ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        })).ToArray();
        while (Volatile.Read(ref parked) < calls.Length)
        {
            await Task.Yield();
        }

        await Task.Delay(50);
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    /// <summary>The held tenant with a maker and two checkers (fixed users), a saved connection, its Pending submission and the first checker's view of it.</summary>
    private static async Task<(WizardActor Maker, WizardActor Checker, WizardActor Checker2, WizardSaveResult Saved, SubmissionRecord Submission, SubmissionView View)> SubmittedAsync()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var checker2 = await AnotherAsync(maker, CheckerCodes);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        return (maker, checker, checker2, saved, submission, await checker.Approvals.GetAsync(submission.SubmissionId, default));
    }

    /// <summary>(a) Two different approvers approve the same submission at the same moment, 20 times: exactly one succeeds, the other is 409 SUBMISSION_NOT_PENDING (or SUBMISSION_STALE), the version is published once, and the audit holds one Error.</summary>
    [Fact]
    public async Task TwoApprovers_ExactlyOneWins()
    {
        for (var i = 0; i < Iterations; i++)
        {
            var (maker, checker, checker2, saved, submission, view) = await SubmittedAsync();

            var outcomes = await RaceAsync(
                () => checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default),
                () => checker2.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default));

            Assert.Equal(1, outcomes.Count(o => o is null));
            var loser = Assert.IsType<AgentCatalogConflictException>(outcomes.Single(o => o is not null));
            Assert.Contains(loser.Code, new[] { "SUBMISSION_NOT_PENDING", "SUBMISSION_STALE" });
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Published';", ("@D", saved.DefinitionId)));
            Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Active';", ("@C", saved.ConnectionId)));
            var events = maker.Audit.Events.Where(e => e.SubmissionId == submission.SubmissionId && e.Action == WizardAuditAction.Approved).ToList();
            Assert.Equal(1, events.Count(e => e.Outcome == WizardAuditOutcome.Error));
            Assert.InRange(events.Count(e => e.Outcome == WizardAuditOutcome.Granted), 1, 2);
            Assert.Equal(Assert.Single(events, e => e.Outcome == WizardAuditOutcome.Error).ReasonCode, loser.Code);
        }
    }

    /// <summary>(b) An approval races a wizard save of new content, 20 times: the approval either publishes exactly the content the approver saw (the recorded hashes), or it is 409 SUBMISSION_STALE because the save superseded the submission. Content the approver never saw is never published.</summary>
    [Fact]
    public async Task ApproveVersusSave_NeverApprovesUnseenContent()
    {
        for (var i = 0; i < Iterations; i++)
        {
            var (maker, checker, _, saved, submission, view) = await SubmittedAsync();
            var name = (await maker.Connections.GetAsync(saved.ConnectionId, default)).Connection.Name;

            var outcomes = await RaceAsync(
                () => checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default),
                () => maker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: name, operations: new[] { Operation("unseen_op", "/unseen") }), default));

            Assert.Null(outcomes[1]);
            if (outcomes[0] is not null)
            {
                var refused = Assert.IsType<AgentCatalogConflictException>(outcomes[0]);
                Assert.Equal("SUBMISSION_STALE", refused.Code);
                Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Published';", ("@D", saved.DefinitionId)));
            }
            else
            {
                Assert.Equal(view.ManifestSha256, await TextAsync("SELECT ManifestSha256 FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Published';", ("@D", saved.DefinitionId)));
            }

            Assert.DoesNotContain("unseen_op", await TextAsync("SELECT ISNULL(MAX(ManifestJson), N'') FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Published';", ("@D", saved.DefinitionId)) ?? string.Empty, StringComparison.Ordinal);
        }
    }

    /// <summary>(c) Two concurrent submissions of one connection, 20 times: exactly one is accepted and the other is 409 SUBMISSION_ALREADY_PENDING; one Pending row.</summary>
    [Fact]
    public async Task TwoSubmits_ExactlyOnePending()
    {
        for (var i = 0; i < Iterations; i++)
        {
            var (_, maker, _) = await NewTenantAsync(HeldTenant);
            var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

            var outcomes = await RaceAsync(
                () => maker.Approvals.SubmitAsync(saved.ConnectionId, default),
                () => maker.Approvals.SubmitAsync(saved.ConnectionId, default));

            Assert.Equal(1, outcomes.Count(o => o is null));
            Assert.Equal("SUBMISSION_ALREADY_PENDING", Assert.IsType<AgentCatalogConflictException>(outcomes.Single(o => o is not null)).Code);
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND Status = N'Pending';", ("@C", saved.ConnectionId)));
        }
    }

    /// <summary>QA-A03: a contributor who gets past the service pre-check (the contributor row appears between the pre-check and the lock) is stopped by the trigger 50494 or 50495; the trigger error is translated to MAKER_CHECKER and an Error follow-up is written after the Granted pre-audit.</summary>
    [Fact]
    public async Task TriggerRefusal_AfterGrantedPreAudit_WritesAnErrorFollowUp()
    {
        var (maker, checker, _, saved, submission, view) = await SubmittedAsync();
        // The checker becomes a contributor AFTER the service has no way to know it from its pre-check: a row inserted straight into the contributor table.
        await ExecAsync(
            "INSERT INTO connectors.ConnectionDraftContributors (TenantId, ConnectionId, RevisionId, UserId) VALUES (@T, @C, @R, @U);",
            ("@T", maker.TenantId), ("@C", saved.ConnectionId), ("@R", submission.RevisionId), ("@U", checker.UserId));
        var service = ApproveWithoutPreCheck(checker);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => service.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default));

        var events = checker.Audit.Events.Where(e => e.SubmissionId == submission.SubmissionId && e.Action == WizardAuditAction.Approved).ToList();
        Assert.Contains(events, e => e.Outcome == WizardAuditOutcome.Granted);
        Assert.Contains(events, e => e.Outcome == WizardAuditOutcome.Error && e.ReasonCode == "MAKER_CHECKER");
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
    }

    /// <summary>An approval service whose contributor knowledge is empty at pre-check time and under the lock: the SQL trigger is the only thing standing between a contributor and the approval.</summary>
    private static IConnectionApprovalService ApproveWithoutPreCheck(WizardActor checker)
    {
        var inner = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionApprovalStore(CatalogTestSupport.ConnectionString);
        var proxy = System.Reflection.DispatchProxy.Create<IConnectionApprovalStore, EmptyContributorsProxy>();
        ((EmptyContributorsProxy)(object)proxy).Inner = inner;
        var connectionStore = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionStore(CatalogTestSupport.ConnectionString);
        var engines = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlRegisteredEngineSource(CatalogTestSupport.ConnectionString);
        return new ConnectionApprovalService(
            proxy, connectionStore, engines, new AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator(), ConnectorServiceSupport.Policy,
            CatalogTestSupport.GuardFor(checker.TenantId, checker.UserId, CheckerCodes), Microsoft.Extensions.Logging.Abstractions.NullLogger<ConnectionApprovalService>.Instance, checker.Audit, HostPolicy);
    }

    /// <summary>Hands the service bundles with no contributors, so the service-level maker-checker check cannot fire and the trigger is exercised.</summary>
    public class EmptyContributorsProxy : System.Reflection.DispatchProxy
    {
        /// <summary>The real store.</summary>
        public IConnectionApprovalStore Inner { get; set; } = null!;

        /// <inheritdoc/>
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            object? result;
            try
            {
                result = targetMethod!.Invoke(Inner, args);
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                throw;
            }

            if (targetMethod.Name == "ReadSubmissionBundleAsync" && result is Task<SubmissionBundle?> task)
            {
                return Strip(task);
            }

            if (targetMethod.Name == "ApproveAsync" && args is { Length: 6 } && args[4] is Action<SubmissionBundle> validate)
            {
                args[4] = new Action<SubmissionBundle>(bundle => validate(bundle with { Contributors = Array.Empty<Guid>() }));
                return targetMethod.Invoke(Inner, args);
            }

            return result;
        }

        /// <summary>Returns the bundle with its contributors removed (null stays null).</summary>
        private static async Task<SubmissionBundle?> Strip(Task<SubmissionBundle?> task) => (await task.ConfigureAwait(false)) is { } bundle ? bundle with { Contributors = Array.Empty<Guid>() } : null;
    }

    /// <summary>Burst of test requests (QA rate-limit review): 15 connections of one tenant request a test at the same moment; no more than the tenant's 10 per minute are accepted, the rest are 429, and exactly 10 rows exist.</summary>
    [Fact]
    public async Task TestRequestBurst_NeverExceedsTheTenantLimit()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        var ids = new List<Guid>();
        for (var i = 0; i < 15; i++)
        {
            ids.Add((await maker.Wizard.SaveDraftAsync(Save(), default)).ConnectionId);
        }

        var outcomes = await RaceAsync(ids.Select<Guid, Func<Task>>(id => () => maker.Connections.RequestConnectionTestAsync(id, new ConnectionTestRequest(null, "reachability"), default)).ToArray());

        Assert.Equal(10, outcomes.Count(o => o is null));
        Assert.All(outcomes.Where(o => o is not null), o => Assert.IsType<ConnectorRateLimitedException>(o));
        Assert.Equal(10, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TenantId = @T;", ("@T", tenant)));
    }

    /// <summary>Burst of import requests: with 24 jobs already in the tenant's last hour, 12 different users request an import at the same moment; exactly 6 are accepted (30 per tenant per hour) and the rest are 429.</summary>
    [Fact]
    public async Task ImportBurst_NeverExceedsTheTenantLimit()
    {
        var (tenant, maker, _) = await NewTenantAsync(HeldTenant);
        for (var i = 0; i < 24; i++)
        {
            await ExecAsync(
                "INSERT INTO connectors.SpecImportJobs (TenantId, RequestedBy, RequestedAt, Format, Status, CompletedAt, OutcomeCode) VALUES (@T, @U, DATEADD(MINUTE, -30, SYSUTCDATETIME()), N'openapi', N'Completed', SYSUTCDATETIME(), N'OK');",
                ("@T", tenant), ("@U", maker.UserId));
        }

        var callers = new List<WizardActor>();
        for (var i = 0; i < 12; i++)
        {
            callers.Add(await AnotherAsync(maker, MakerCodes));
        }

        var outcomes = await RaceAsync(callers.Select<WizardActor, Func<Task>>(c => () => c.Imports.RequestAsync(new SpecImportRequest("openapi", "https://api.example.test/o.json?version=2", null), default)).ToArray());

        Assert.Equal(6, outcomes.Count(o => o is null));
        Assert.All(outcomes.Where(o => o is not null), o => Assert.IsType<ConnectorRateLimitedException>(o));
        Assert.Equal(30, await ScalarAsync("SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T AND RequestedAt > DATEADD(HOUR, -1, SYSUTCDATETIME());", ("@T", tenant)));
    }
}
