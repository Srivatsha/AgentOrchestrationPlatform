// File: CycleFailureTests.cs
// [DB] failure paths of the intake cycle with a scripted mailbox (StubMailbox; no server), review cycle 1:
//   * QA-M2: a credential refusal ends the cycle LEASE_UNAVAILABLE without connecting; three failed cycles in a row pause the intake; the artifact quota abandons the
//     claim (no row left, nothing marked: the message stays on the server for later), pauses the intake ARTIFACT_QUOTA and does not count as a failure; a folder
//     without keyword support pauses the intake KEYWORDS_NOT_SUPPORTED before anything is listed;
//   * QA-M3: messages identified by provider ids (the Graph identity) are stored once each and a second cycle only finds them settled;
//   * EI-R09: unreferenced intake attachments older than 24 hours are expired for the purge; referenced ones are not;
//   * EI-R05: outside Development the Graph hosts are pinned to Microsoft's endpoints.

using System.Data;
using System.Text;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>QA-M2, QA-M3: cycle failure paths over a scripted mailbox.</summary>
[Collection("Dispatcher")]
public sealed class CycleFailureTests
{
    /// <summary>QA-M2: the Broker refuses the lease: the cycle ends LEASE_UNAVAILABLE, nothing connects, the cycle row records the code and the failure streak is one.</summary>
    [Fact]
    public async Task CredentialRefused_LeaseUnavailable_NoConnect()
    {
        var harness = await IntakeHarness.SeedAsync();
        var mailbox = new StubMailboxFactory(new StubMailbox());
        harness.Credentials.RefuseWith = "LEASE_UNAVAILABLE";

        var (code, _) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));

        Assert.Equal("LEASE_UNAVAILABLE", code);
        Assert.Equal(0, mailbox.Connects);
        Assert.Equal("LEASE_UNAVAILABLE", await LastCycleCodeAsync(harness));
        Assert.Equal(1, await StreakAsync(harness));
        Assert.Equal(IntakeStatuses.Running, (await harness.IntakeAsync()).Status);
    }

    /// <summary>
    /// build-project-connections D4: the Broker found no approved link for the intake's project: the cycle sends nothing, finishes PROJECT_NOT_LINKED and PAUSES the intake at once with that reason
    /// (audited intake.paused); it does not wait for three failures, because retrying cannot help until a project admin links the connection.
    /// </summary>
    [Fact]
    public async Task ProjectNotLinked_PausesTheIntakeAtOnce_NoConnect()
    {
        var harness = await IntakeHarness.SeedAsync();
        var mailbox = new StubMailboxFactory(new StubMailbox());
        harness.Credentials.RefuseWith = IntakeReasonCodes.ProjectNotLinked;

        var (code, _) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));

        Assert.Equal("PROJECT_NOT_LINKED", code);
        Assert.Equal(0, mailbox.Connects);
        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
        Assert.Equal("PROJECT_NOT_LINKED", await IntakeHarness.ScalarAsync<string>("SELECT PausedReason FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.Paused && r.ReasonCode == "PROJECT_NOT_LINKED");
    }

    /// <summary>
    /// build-project-connections R3-B5: the Broker passed every policy check and the vault says the intake's login is not there yet: the cycle sends nothing, finishes LOGIN_NOT_IN_VAULT and PAUSES the
    /// intake at once with that reason (audited intake.paused); retrying cannot help until the vault team stores the login.
    /// </summary>
    [Fact]
    public async Task LoginNotInVault_PausesTheIntakeAtOnce_NoConnect()
    {
        var harness = await IntakeHarness.SeedAsync();
        var mailbox = new StubMailboxFactory(new StubMailbox());
        harness.Credentials.RefuseWith = IntakeReasonCodes.LoginNotInVault;

        var (code, _) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));

        Assert.Equal("LOGIN_NOT_IN_VAULT", code);
        Assert.Equal(0, mailbox.Connects);
        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
        Assert.Equal("LOGIN_NOT_IN_VAULT", await IntakeHarness.ScalarAsync<string>("SELECT PausedReason FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.Paused && r.ReasonCode == "LOGIN_NOT_IN_VAULT");
    }

    /// <summary>QA-M2: three failed cycles in a row pause the intake with the last code (audited intake.paused); after two it is still Running.</summary>
    [Fact]
    public async Task ThreeFailedCycles_PausesIntake()
    {
        var harness = await IntakeHarness.SeedAsync();
        var mailbox = new StubMailboxFactory(new StubMailbox());
        harness.Credentials.RefuseWith = "LEASE_UNAVAILABLE";
        await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));
        await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));
        Assert.Equal(IntakeStatuses.Running, (await harness.IntakeAsync()).Status);

        await harness.RunAsync(cycle: harness.Cycle(mailboxes: mailbox));

        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
        Assert.Equal("LEASE_UNAVAILABLE", await IntakeHarness.ScalarAsync<string>("SELECT PausedReason FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.Paused && r.ReasonCode == "LEASE_UNAVAILABLE");
    }

    /// <summary>QA-M2: the artifact store refuses for quota: the claim is abandoned (no message row remains), nothing is marked on the server (the message stays there for
    /// a later cycle), the intake is paused ARTIFACT_QUOTA (audited) and the failure streak is not counted.</summary>
    [Fact]
    public async Task ArtifactQuota_ClaimAbandoned_IntakePaused_MessageStaysOnServer()
    {
        var harness = await IntakeHarness.SeedAsync();
        var stub = new StubMailbox();
        stub.Messages.Add(new StubMessage(1, null, Encoding.UTF8.GetBytes(Mailbox.Invoice(1))));
        harness.Artifacts.RefuseWith = "ARTIFACT_QUOTA_EXCEEDED";

        var (code, _) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: new StubMailboxFactory(stub)));

        Assert.Equal(IntakeReasonCodes.ArtifactQuota, code);
        Assert.Equal(0, await harness.CountAsync());
        Assert.Empty(stub.Marks);
        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.Paused && r.ReasonCode == IntakeReasonCodes.ArtifactQuota);
        Assert.Equal(0, await StreakAsync(harness));
    }

    /// <summary>QA-M2: Keyword mode on a folder that does not accept custom keywords: the intake is paused KEYWORDS_NOT_SUPPORTED before anything is listed or claimed.</summary>
    [Fact]
    public async Task KeywordsNotSupported_PausesBeforeListing()
    {
        var harness = await IntakeHarness.SeedAsync();
        var stub = new StubMailbox { Folder = new MailboxFolderState(1, KeywordsSupported: false, MoveSupported: true) };
        stub.Messages.Add(new StubMessage(1, null, Encoding.UTF8.GetBytes(Mailbox.Invoice(1))));

        var (code, counts) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: new StubMailboxFactory(stub)));

        Assert.Equal(MailboxErrorCodes.KeywordsNotSupported, code);
        Assert.Equal(0, counts.Listed);
        Assert.Equal(0, await harness.CountAsync());
        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);
    }

    /// <summary>QA-M3: two messages identified by provider ids are each stored once (the row carries the provider id) and marked by provider id; a second cycle sees them
    /// settled and stores nothing more.</summary>
    [Fact]
    public async Task ProviderIds_StoredOncePerProviderId()
    {
        var harness = await IntakeHarness.SeedAsync();
        var stub = new StubMailbox();
        stub.Messages.Add(new StubMessage(0, "AAMk-provider-1", Encoding.UTF8.GetBytes(Mailbox.Invoice(1))));
        stub.Messages.Add(new StubMessage(0, "AAMk-provider-2", Encoding.UTF8.GetBytes(Mailbox.Invoice(2))));
        var factory = new StubMailboxFactory(stub);

        await harness.RunAsync(cycle: harness.Cycle(mailboxes: factory));
        var (code, counts) = await harness.RunAsync(cycle: harness.Cycle(mailboxes: factory));

        Assert.Equal(("OK", 0), (code, counts.Stored));
        Assert.Equal(2, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(2, await harness.CountAsync());
        Assert.Equal("AAMk-provider-1,AAMk-provider-2", await IntakeHarness.ScalarAsync<string>(
            "SELECT STRING_AGG(ProviderMessageId, N',') WITHIN GROUP (ORDER BY ProviderMessageId) FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Equal(new[] { "AAMk-provider-1", "AAMk-provider-2" }, stub.Marks.Where(m => m.Kind == MailboxMarkKind.Processed).Select(m => m.ProviderMessageId!).Distinct().OrderBy(p => p, StringComparer.Ordinal));
        Assert.Equal(2, harness.Artifacts.Stored.Count);
    }

    /// <summary>The result code of the intake's latest cycle row.</summary>
    private static Task<string> LastCycleCodeAsync(IntakeHarness h) => IntakeHarness.ScalarAsync<string>(
        "SELECT TOP (1) ResultCode FROM intake.IntakeCycles WHERE IntakeId = @I ORDER BY StartedAt DESC;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);

    /// <summary>The intake's consecutive failed cycles (0 before its first cycle).</summary>
    private static Task<int> StreakAsync(IntakeHarness h) => IntakeHarness.ScalarAsync<int>(
        "SELECT ISNULL((SELECT ConsecutiveFailures FROM intake.IntakeMailboxState WHERE IntakeId = @I), 0);", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);
}

/// <summary>EI-R09: unreferenced intake attachments are expired after 24 hours.</summary>
[Collection("Dispatcher")]
public sealed class IntakeArtifactHousekeepingTests
{
    /// <summary>EI-R09: two attachments written for a message through the REAL artifact store, one referenced by an attachment row: 25 hours later only the unreferenced
    /// one is expired (ExpiresAt moved to now, so the artifact purge deletes it); at write time nothing is expired.</summary>
    [Fact]
    public async Task UnreferencedAfter24h_Expired_ReferencedKept()
    {
        var harness = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(harness);
        using var store = new RealArtifactStore();
        var referenced = (await store.Writer.WriteAsync(harness.TenantId, harness.ProjectId, message, "application/pdf", Mailbox.Pdf(1), CancellationToken.None)).ArtifactId!.Value;
        var orphan = (await store.Writer.WriteAsync(harness.TenantId, harness.ProjectId, message, "application/pdf", Mailbox.Pdf(2), CancellationToken.None)).ArtifactId!.Value;
        await IntakeHarness.ExecAsync(
            "INSERT INTO intake.MessageAttachments (MessageId, ArtifactId, TenantId, Ordinal, FileName, ContentType, SizeBytes, Sha256) VALUES (@M, @A, @T, 1, N'invoice.pdf', N'application/pdf', 10, REPLICATE('b', 64));", c =>
            {
                c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = message;
                c.Parameters.Add("@A", SqlDbType.UniqueIdentifier).Value = referenced;
                c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = harness.TenantId;
            });
        var housekeeping = new IntakeArtifactHousekeeping(() => IntakeHarness.ConnectionString);
        var expiresAt = (Guid id) => IntakeHarness.ScalarAsync<DateTime>("SELECT ExpiresAt FROM artifacts.Artifacts WHERE ArtifactId = @A;", c => c.Parameters.Add("@A", SqlDbType.UniqueIdentifier).Value = id);
        var before = (await expiresAt(referenced), await expiresAt(orphan));

        await housekeeping.ExpireUnreferencedAsync(DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(before, (await expiresAt(referenced), await expiresAt(orphan)));

        var later = DateTime.UtcNow.AddHours(25);
        Assert.True(await housekeeping.ExpireUnreferencedAsync(later, CancellationToken.None) >= 1);
        Assert.Equal(before.Item1, await expiresAt(referenced));
        Assert.True(await expiresAt(orphan) <= later);
    }
}

/// <summary>EI-R05: Graph host pinning.</summary>
public sealed class GraphOptionsValidatorTests
{
    /// <summary>EI-R05: outside Development, a Graph base or authority other than https://graph.microsoft.com and https://login.microsoftonline.com (port 443) fails
    /// validation (the host does not start); the defaults pass everywhere; Development may point both at a loopback stub.</summary>
    [Fact]
    public void GraphHostsPinnedOutsideDevelopment()
    {
        Assert.False(new EmailIntakeOptionsValidator("Production").Validate(null, new EmailIntakeOptions()).Failed);
        foreach (var (baseUrl, authority) in new[]
        {
            ("https://graph.attacker.example/v1.0", "https://login.microsoftonline.com"),
            ("https://graph.microsoft.com/v1.0", "https://login.attacker.example"),
            ("http://graph.microsoft.com/v1.0", "https://login.microsoftonline.com"),
            ("https://graph.microsoft.com:8443/v1.0", "https://login.microsoftonline.com"),
            ("https://user@graph.microsoft.com/v1.0", "https://login.microsoftonline.com"),
        })
        {
            var options = new EmailIntakeOptions();
            options.Graph.BaseUrl = baseUrl;
            options.Graph.AuthorityUrl = authority;
            Assert.True(new EmailIntakeOptionsValidator("Production").Validate(null, options).Failed, baseUrl + " " + authority);
            Assert.True(new EmailIntakeOptionsValidator("Staging").Validate(null, options).Failed, baseUrl + " " + authority);
        }

        var stub = new EmailIntakeOptions();
        stub.Graph.BaseUrl = "http://127.0.0.1:6899/v1.0";
        stub.Graph.AuthorityUrl = "http://127.0.0.1:6899";
        Assert.False(new EmailIntakeOptionsValidator("Development").Validate(null, stub).Failed);
    }
}
