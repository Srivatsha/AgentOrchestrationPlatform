// File: IntakeArtifactAndJobTests.cs
// Named controls of the email intake threat model that need the real artifact store or the job and grant tables:
//   * EI-C27 IntakeArtifactTests.StoredWithTenantProjectAndHash: a cycle through the REAL artifact store (RealArtifactStore) stores the attachment owned by the message (RunId
//     NULL), under the intake's tenant and project, with the sniffed content type, Committed and sealed (ciphertext hash, the plaintext never on disk), and the attachment
//     row's SHA-256 is the plaintext's; the content decrypts back to the exact bytes; another tenant cannot read it.
//   * EI-C03 MailboxTestJobTests.RowCarriesIdsOnly: a Test or Discover request writes a row of ids, kind and status only (no server, user name, password or folder
//     text), and the table has no column that could hold one.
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

/// <summary>EI-C03: job rows carry ids only.</summary>
[Collection("Dispatcher")]
public sealed class MailboxTestJobTests
{
    /// <summary>EI-C03: the job row holds ids, kind, status and the requester; no column of the table could hold a server, login, password or folder name.</summary>
    [Fact]
    public async Task RowCarriesIdsOnly()
    {
        var harness = await IntakeHarness.SeedAsync();
        var service = new IntakeService(new SqlIntakeApiStore(() => IntakeHarness.ConnectionString), new FakeCaller(harness.TenantId, harness.AuthorId, harness.ProjectId), new RecordingAudit());

        var job = await service.RequestJobAsync(harness.ConnectionId, "test", CancellationToken.None);

        var columns = await IntakeHarness.ScalarAsync<string>("SELECT STRING_AGG(name, N',') WITHIN GROUP (ORDER BY name) FROM sys.columns WHERE object_id = OBJECT_ID(N'intake.MailboxJobs');");
        Assert.Equal(
            "ClaimedAt,ClaimedBy,CompletedAt,ConnectionId,FoldersJson,JobId,KeywordsSupported,Kind,MoveSupported,RequestedAt,RequestedBy,ResultCode,RevisionId,Status,TenantId",
            columns);
        var row = await IntakeHarness.ScalarAsync<string>(
            "SELECT (SELECT * FROM intake.MailboxJobs WHERE JobId = @J FOR JSON PATH, INCLUDE_NULL_VALUES);", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = job.JobId);
        Assert.Contains("\"Kind\":\"Test\"", row, StringComparison.Ordinal);
        Assert.Contains("\"FoldersJson\":null", row, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "127.0.0.1", GreenMailServer.User, GreenMailServer.MarkerPassword, "INBOX", "imaps" })
        {
            Assert.DoesNotContain(forbidden, row, StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>Migration 0059 grants.</summary>
public sealed class IntakeGrantMigrationTests
{
    /// <summary>The Runner role may INSERT intake.MessageArtifactGrants (no DENY INSERT, even on a database that ran the draft script); UPDATE and DELETE are denied.</summary>
    [Fact]
    public async Task RunnerMayInsertArtifactGrants_UpdateDeleteDenied()
    {
        var denies = await IntakeHarness.ScalarAsync<string>(
            @"SELECT ISNULL(STRING_AGG(p.permission_name, N',') WITHIN GROUP (ORDER BY p.permission_name), N'') FROM sys.database_permissions p
              JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id
              WHERE p.major_id = OBJECT_ID(N'intake.MessageArtifactGrants') AND r.name = N'runner_restrictions' AND p.state_desc = N'DENY';");
        var roleExists = await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM sys.database_principals WHERE name = N'runner_restrictions';");
        Assert.Equal(roleExists == 0 ? string.Empty : "DELETE,UPDATE", denies);
    }
}

/// <summary>The real dispatch store limited to ONE intake, so a test's dispatcher pass never delivers another test's stored messages.</summary>
internal sealed class OneIntakeDispatchStore : IIntakeDispatchStore
{
    private readonly SqlIntakeDispatchStore _inner = new(() => IntakeHarness.ConnectionString);
    private readonly Guid _intakeId;

    /// <summary>Creates the store.</summary>
    /// <param name="intakeId">The only intake whose messages are listed.</param>
    public OneIntakeDispatchStore(Guid intakeId) => _intakeId = intakeId;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken) =>
        (await _inner.ListStoredAsync(int.MaxValue / 2, cancellationToken)).Where(c => c.IntakeId == _intakeId).Take(take).ToList();

    /// <inheritdoc/>
    public Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken) => _inner.GetTargetAsync(tenantId, intakeId, cancellationToken);

    /// <inheritdoc/>
    public Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, CancellationToken cancellationToken) =>
        _inner.DeliverToQueueAsync(messageId, queueId, reference, payloadJson, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken) => _inner.MarkDeliveredRunAsync(messageId, runId, cancellationToken);

    /// <inheritdoc/>
    public Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken) =>
        _inner.MarkFailedAndPauseAsync(messageId, tenantId, intakeId, reason, cancellationToken);
}
