// File: IntakeArtifactAndJobTests.cs
// Named controls of the email intake threat model that need the real artifact store or the job and grant tables:
//   * EI-C27 IntakeArtifactTests.StoredWithTenantProjectAndHash: a cycle through the REAL artifact store (RealArtifactStore) stores the attachment owned by the message (RunId
//     NULL), under the intake's tenant and project, with the sniffed content type, Committed and sealed (ciphertext hash, the plaintext never on disk), and the attachment
//     row's SHA-256 is the plaintext's; the content decrypts back to the exact bytes; another tenant cannot read it.
//   * EI-C03 MailboxTestJobTests.RowCarriesIdsOnly: a Test or Discover request writes a row of ids, kind and status from the caller, plus the revision's details
//     snapshot the store copies itself (EI-R01); no user name, password or folder text, and no column that could hold one.
//   * EI-R01 MailboxTestJobTests.MailboxJobSnapshot_DetailsEditedAfterRequest_ClaimUsesSnapshot: an edit of the Draft details after the request never changes the
//     server the Runner's claim dials.
//   * Migration 0059: the Runner (queue consumer) may INSERT message artifact grants; UPDATE and DELETE stay denied.

using System.Data;
using System.Security.Cryptography;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>EI-C27 against the real artifact store (the read rule and grants are in PlatformSideTests).</summary>
public sealed partial class IntakeArtifactTests
{
    /// <summary>EI-C27: owned by the message, tenant and project of the intake, content type, Committed, sealed, hash of the plaintext, decrypts to the same bytes, foreign tenant cannot read.</summary>
    [ImapFact]
    public async Task StoredWithTenantProjectAndHash()
    {
        // Its own folder, so the test never races the INBOX tests of the GreenMailMailbox collection.
        var pdf = Mailbox.Pdf(27);
        var folder = "Art" + Guid.NewGuid().ToString("N")[..8];
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            raw.Command("CREATE \"" + folder + "\"");
            raw.Append(folder, MailMessages.Mixed("ap@supplier.example", "Invoice 27", "Please pay", new[] { ("invoice-27.pdf", "application/pdf", pdf) }));
        }

        var harness = await IntakeHarness.SeedAsync();
        await IntakeHarness.ExecAsync("UPDATE intake.Intakes SET Folder = @F WHERE IntakeId = @I;", c =>
        {
            c.Parameters.Add("@F", SqlDbType.NVarChar, 255).Value = folder;
            c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId;
        });
        using var store = new RealArtifactStore();

        var (code, counts) = await harness.RunAsync(cycle: harness.Cycle(artifacts: store.Writer));

        Assert.Equal(("OK", 1), (code, counts.Stored));
        var messageId = await IntakeHarness.ScalarAsync<Guid>("SELECT MessageId FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        var row = await IntakeHarness.ScalarAsync<string>(
            @"SELECT CONCAT(a.TenantId, N'|', a.ProjectId, N'|', ISNULL(CONVERT(NVARCHAR(36), a.RunId), N'null'), N'|', a.IntakeMessageId, N'|', a.ContentType, N'|', a.State, N'|', a.SizeBytes, N'|',
                     CASE WHEN a.CiphertextSha256 IS NULL THEN N'unsealed' ELSE N'sealed' END, N'|', LOWER(m.Sha256), N'|', CONVERT(NVARCHAR(36), a.ArtifactId))
              FROM artifacts.Artifacts a JOIN intake.MessageAttachments m ON m.ArtifactId = a.ArtifactId WHERE a.IntakeMessageId = @M;",
            c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = messageId);
        var parts = row.Split('|');
        Assert.Equal(harness.TenantId, Guid.Parse(parts[0]));
        Assert.Equal(harness.ProjectId, Guid.Parse(parts[1]));
        Assert.Equal("null", parts[2]);
        Assert.Equal(messageId, Guid.Parse(parts[3]));
        Assert.Equal(("application/pdf", "Committed", pdf.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), "sealed"), (parts[4], parts[5], parts[6], parts[7]));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(pdf)).ToLowerInvariant(), parts[8]);

        var artifactId = Guid.Parse(parts[9]);
        var metadata = await store.Reader.FindReadableAsync(harness.TenantId, artifactId, CancellationToken.None);
        Assert.NotNull(metadata);
        Assert.Equal(pdf, await store.Reader.ReadPlaintextAsync(metadata!, CancellationToken.None));
        Assert.Null(await store.Reader.FindReadableAsync(Guid.NewGuid(), artifactId, CancellationToken.None));
        Assert.DoesNotContain("invoice 27", store.StoredBytesText(), StringComparison.Ordinal);
        Assert.Contains(Path.Combine("intake", messageId.ToString("D")), string.Join("\n", Directory.EnumerateFiles(store.Root, "*", SearchOption.AllDirectories)), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>EI-C03: job rows carry ids from the caller only; EI-R01: plus the revision's (non-secret) details snapshot the store copies itself.</summary>
[Collection("Dispatcher")]
public sealed class MailboxTestJobTests
{
    /// <summary>EI-C03, EI-R01: the job row holds ids, kind, status, the requester and the revision's details snapshot (copied by the store from the revision row, never from
    /// the request); no column could hold a login, password or folder name, and none does.</summary>
    [Fact]
    public async Task RowCarriesIdsOnly()
    {
        var harness = await IntakeHarness.SeedAsync();
        var service = new IntakeService(new SqlIntakeApiStore(() => IntakeHarness.ConnectionString), new FakeCaller(harness.TenantId, harness.AuthorId, harness.ProjectId), new RecordingAudit());

        var job = await service.RequestJobAsync(harness.ConnectionId, "test", CancellationToken.None);

        var columns = await IntakeHarness.ScalarAsync<string>("SELECT STRING_AGG(name, N',') WITHIN GROUP (ORDER BY name) FROM sys.columns WHERE object_id = OBJECT_ID(N'intake.MailboxJobs');");
        Assert.Equal(
            "ClaimedAt,ClaimedBy,CompletedAt,ConnectionId,FoldersJson,JobId,KeywordsSupported,Kind,MailboxAddress,MoveSupported,Port,Protocol,RecipientAddress,RequestedAt,RequestedBy,ResultCode,RevisionId,SecurityMode,SendAsAddress,ServerName,SmtpPort,SmtpSecurity,SmtpServer,Status,TenantId",
            columns);
        var row = await IntakeHarness.ScalarAsync<string>(
            "SELECT (SELECT * FROM intake.MailboxJobs WHERE JobId = @J FOR JSON PATH, INCLUDE_NULL_VALUES);", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = job.JobId);
        Assert.Contains("\"Kind\":\"Test\"", row, StringComparison.Ordinal);
        Assert.Contains("\"FoldersJson\":null", row, StringComparison.Ordinal);
        Assert.Contains("\"ServerName\":\"127.0.0.1\",\"Port\":6894", row, StringComparison.Ordinal);
        foreach (var forbidden in new[] { GreenMailServer.User, GreenMailServer.MarkerPassword, "INBOX", "imaps" })
        {
            Assert.DoesNotContain(forbidden, row, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>EI-R01 edit race (database side): a job requested for the Draft revision snapshots its details; the Draft's server is then changed through the details
    /// save; the Runner's claim still dials the snapshot (the same row the Broker decides on), never the edited server.</summary>
    [Fact]
    public async Task MailboxJobSnapshot_DetailsEditedAfterRequest_ClaimUsesSnapshot()
    {
        var harness = await IntakeHarness.SeedAsync();
        await MailboxJobs.AddDraftAsync(harness, "imap.listed.example.test");
        var caller = new FakeCaller(harness.TenantId, harness.AuthorId, harness.ProjectId);
        var service = new IntakeService(new SqlIntakeApiStore(() => IntakeHarness.ConnectionString), caller, new RecordingAudit());
        var job = await service.RequestJobAsync(harness.ConnectionId, "test", CancellationToken.None);

        await service.PutDraftDetailsAsync(harness.ConnectionId, new MailboxDetails("imap", "imap.unlisted.example.test", 993, "implicitTls", null), CancellationToken.None);
        await MailboxJobs.ExpireOtherPendingAsync(job.JobId);
        var claimed = await new SqlMailboxJobStore(() => IntakeHarness.ConnectionString).ClaimNextAsync("test", CancellationToken.None);

        Assert.NotNull(claimed);
        Assert.Equal(job.JobId, claimed!.JobId);
        Assert.Equal("imap.listed.example.test", claimed.Connection!.Target.Server);
        Assert.Equal("imap.unlisted.example.test", (await new SqlIntakeApiStore(() => IntakeHarness.ConnectionString).GetDetailsAsync(harness.TenantId, harness.ConnectionId, claimed.Connection.RevisionId, CancellationToken.None))!.Server);
    }
}

/// <summary>Mailbox job helpers.</summary>
internal static class MailboxJobs
{
    /// <summary>Adds a Draft revision (number 2, by the author) with IMAP details on the server.</summary>
    public static Task<Guid> AddDraftAsync(IntakeHarness h, string server) => AddDraftCoreAsync(h, server);

    /// <summary>Expires every other Pending job in the TEST database (the claim takes the oldest Pending job database-wide, and other suites leave Pending jobs behind).</summary>
    public static Task ExpireOtherPendingAsync(Guid keep) => IntakeHarness.ExecAsync(
        "UPDATE intake.MailboxJobs SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE Status = N'Pending' AND JobId <> @J;",
        c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = keep);

    private static async Task<Guid> AddDraftCoreAsync(IntakeHarness h, string server)
    {
        var revision = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy)
VALUES (@R, @C, @T, 2, N'Draft', CONCAT(N'imaps://', @S, N':993'), N'Mailbox', N'mailbox-intake', @A);
INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', @S, 993, N'implicitTls');", c =>
        {
            c.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = revision;
            c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = h.ConnectionId;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@A", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
            c.Parameters.Add("@S", SqlDbType.NVarChar, 253).Value = server;
        });
        return revision;
    }
}

/// <summary>Migration 0059 grants.</summary>
public sealed class IntakeGrantMigrationTests
{
    /// <summary>The Runner role may NOT write intake.MessageArtifactGrants: INSERT (denied by migration 0060: the Platform API queue consumer is the only writer), UPDATE and DELETE are all denied.</summary>
    [Fact]
    public async Task RunnerMayNotWriteArtifactGrants_InsertUpdateDeleteDenied()
    {
        var denies = await IntakeHarness.ScalarAsync<string>(
            @"SELECT ISNULL(STRING_AGG(p.permission_name, N',') WITHIN GROUP (ORDER BY p.permission_name), N'') FROM sys.database_permissions p
              JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id
              WHERE p.major_id = OBJECT_ID(N'intake.MessageArtifactGrants') AND r.name = N'runner_restrictions' AND p.state_desc = N'DENY';");
        var roleExists = await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM sys.database_principals WHERE name = N'runner_restrictions';");
        Assert.Equal(roleExists == 0 ? string.Empty : "DELETE,INSERT,UPDATE", denies);
    }
}

/// <summary>The real dispatch store limited to ONE intake, so a test's dispatcher pass never delivers another test's stored messages.</summary>
internal sealed class OneIntakeDispatchStore : DelegatingDispatchStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="intakeId">The only intake whose messages are listed.</param>
    public OneIntakeDispatchStore(Guid intakeId)
        : base(intakeId)
    {
    }
}
