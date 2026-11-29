// File: EmailSendStoreTests.cs
// build-send-email-step: the REAL SQL send-once record (SqlEmailSendStore over execution.EmailSends, migration 0078) in the test database. It proves the guard the step relies on: of any number of
// concurrent claims of one (run, node, NodeVisitCount) exactly ONE is Claimed; a second caller gets the recorded outcome (Sent with the exact recorded output, Failed with the code) or "in doubt"
// while the first never recorded one; a different NodeVisitCount (a loop iteration) is its own row; a row leaves Sending exactly once; a foreign run id cannot be claimed (the FK). The tests run in
// the seeded Dev Tenant with one workflow, version and run of their own, removed at the end. No tenant, user or database is created.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Owns one workflow and run for the store tests and removes them at the end.</summary>
public sealed class EmailSendStoreFixture : IAsyncLifetime
{
    /// <summary>The seeded Dev Tenant.</summary>
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The workflow.</summary>
    public Guid WorkflowId { get; } = Guid.NewGuid();

    /// <summary>The run every test claims for.</summary>
    public Guid RunId { get; } = Guid.NewGuid();

    /// <summary>The store under test.</summary>
    public SqlEmailSendStore Store { get; } = new(SqlTestSupport.ConnectionString);

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, version) = await SeedWorkflowAsync(connection, TenantId, WorkflowId, "end", new[] { N("end", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        await SqlTestSupport.SeedRunHistoryAsync(connection, RunId, TenantId, version);
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        try
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
DELETE FROM execution.EmailSends WHERE RunId = @R;
DELETE FROM execution.RunOutputs WHERE RunId = @R;
DELETE FROM execution.RunHistory WHERE RunId = @R;
DELETE FROM registry.WorkflowPromotions WHERE WorkflowId = @W;
DELETE FROM registry.WorkflowVersions WHERE WorkflowId = @W;
DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;";
            command.Parameters.AddWithValue("@R", RunId);
            command.Parameters.AddWithValue("@W", WorkflowId);
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // cleanup only: the app role may not delete send records; the rows are keyed to this run and harmless
        }
    }
}

/// <summary>The send-once record over the real database.</summary>
public sealed class EmailSendStoreTests : IClassFixture<EmailSendStoreFixture>
{
    private readonly EmailSendStoreFixture _fx;

    /// <summary>Receives the fixture.</summary>
    /// <param name="fixture">The fixture.</param>
    public EmailSendStoreTests(EmailSendStoreFixture fixture) => _fx = fixture;

    private static readonly Guid Connection = Guid.NewGuid();

    /// <summary>Of 12 concurrent claims of one execution exactly one is Claimed; the others find it in doubt.</summary>
    [Fact]
    public async Task ConcurrentClaims_OnlyOneWins()
    {
        var claims = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "race", 1, Connection, CancellationToken.None)));

        Assert.Single(claims, c => c.Outcome == EmailSendClaim.Claimed);
        Assert.Equal(11, claims.Count(c => c.Outcome == EmailSendClaim.InDoubt));
    }

    /// <summary>A recorded send returns the exact recorded output to a second caller; a next visit is its own row.</summary>
    [Fact]
    public async Task RecordedSend_IsReturnedToTheSecondCaller()
    {
        var first = await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "sent", 1, Connection, CancellationToken.None);
        Assert.Equal(EmailSendClaim.Claimed, first.Outcome);
        var json = "{\"sent\":true,\"messageId\":\"m@corp.example\"}";
        await _fx.Store.CompleteSentAsync(_fx.RunId, "sent", 1, Guid.NewGuid(), Guid.NewGuid(), "m@corp.example", 2, json, CancellationToken.None);

        var again = await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "sent", 1, Connection, CancellationToken.None);
        Assert.Equal(EmailSendClaim.AlreadySent, again.Outcome);
        Assert.Equal(json, again.ResultJson);

        var nextVisit = await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "sent", 2, Connection, CancellationToken.None);
        Assert.Equal(EmailSendClaim.Claimed, nextVisit.Outcome);
        var otherNode = await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "other", 1, Connection, CancellationToken.None);
        Assert.Equal(EmailSendClaim.Claimed, otherNode.Outcome);
    }

    /// <summary>A recorded failure is returned with its code and is never retried; a row leaves Sending exactly once.</summary>
    [Fact]
    public async Task RecordedFailure_IsReturned_AndOnlyOneCompletionCounts()
    {
        await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "failed", 1, Connection, CancellationToken.None);
        await _fx.Store.CompleteFailedAsync(_fx.RunId, "failed", 1, null, null, "SEND_REFUSED", CancellationToken.None);
        await _fx.Store.CompleteSentAsync(_fx.RunId, "failed", 1, null, null, "late@corp.example", 1, "{\"sent\":true}", CancellationToken.None);

        var again = await _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, _fx.RunId, "failed", 1, Connection, CancellationToken.None);
        Assert.Equal(EmailSendClaim.AlreadyFailed, again.Outcome);
        Assert.Equal("SEND_REFUSED", again.ErrorCode);
    }

    /// <summary>A run that does not exist cannot be claimed (the foreign key): the store throws and nothing can be sent.</summary>
    [Fact]
    public async Task UnknownRun_CannotBeClaimed() =>
        await Assert.ThrowsAsync<SqlException>(() => _fx.Store.ClaimAsync(EmailSendStoreFixture.TenantId, Guid.NewGuid(), "n", 1, Connection, CancellationToken.None));
}
