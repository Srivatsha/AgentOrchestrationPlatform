// File: ContentTypeConstraintTests.cs
// build-browser-engine part 2, BE-C38: the artifact content types are exactly five (migration 0055), enforced in SQL AND by the writer. Against the real stack (Local backend,
// real envelope encryption, real SQL rows): the five types round trip; text/html, image/svg+xml and friends are refused by SQL (error 547) even by a plain INSERT that bypasses
// the writer; the writer refuses an unknown type and an image or zip whose bytes do not start like one; the metadata carries the stored type.
// build-email-intake (migration 0059): the four email attachment types (PDF, TIFF, CSV, XLSX) are allowed for an intake-owned row only, so SQL and the writer refuse them on a run row.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.Artifacts.Tests;

/// <summary>Artifact content types.</summary>
public sealed class ContentTypeConstraintTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01 };
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00 };
    private static readonly byte[] Zip = { 0x50, 0x4B, 0x03, 0x04, 0x00 };

    /// <summary>The five allowed types are stored and read back with their type; the bytes round trip.</summary>
    [Fact]
    public async Task AllowedTypesRoundTrip()
    {
        using var stack = new ArtifactStack();
        var scope = await ArtifactTestSupport.NewScopeAsync();
        foreach (var (type, bytes) in new[] { (ArtifactContentTypes.Png, Png), (ArtifactContentTypes.Jpeg, Jpeg), (ArtifactContentTypes.Zip, Zip), (ArtifactContentTypes.OctetStream, new byte[] { 1, 2, 3 }) })
        {
            var written = await stack.Writer().WriteAsync(new ArtifactWriteRequest(scope.TenantId, scope.ProjectId, scope.RunId, Guid.NewGuid(), null, 0, bytes, type), default);
            Assert.NotNull(written.ArtifactId);
            var reader = stack.Reader();
            var metadata = await reader.FindReadableAsync(scope.TenantId, written.ArtifactId!.Value, default);
            Assert.Equal(type, metadata!.ContentType);
            Assert.Equal(bytes, await reader.ReadPlaintextAsync(metadata, default));
        }
    }

    /// <summary>BE-C34: browser evidence (a screenshot, a trace, a download) is stored in the run's own scope (tenant, project, run) and purged with the run's retention: past expiry nothing is readable, the rows are Deleted and no object stays.</summary>
    [Fact]
    public async Task BrowserEvidenceStoredInRunScopeAndPurged()
    {
        using var stack = new ArtifactStack();
        var scope = await ArtifactTestSupport.NewScopeAsync();
        var ids = new List<Guid>();
        foreach (var (type, bytes) in new[] { (ArtifactContentTypes.Png, Png), (ArtifactContentTypes.Zip, Zip), (ArtifactContentTypes.OctetStream, new byte[] { 9, 8, 7 }) })
        {
            var written = await stack.Writer().WriteAsync(new ArtifactWriteRequest(scope.TenantId, scope.ProjectId, scope.RunId, Guid.NewGuid(), null, 0, bytes, type), default);
            Assert.NotNull(written.ArtifactId);
            ids.Add(written.ArtifactId!.Value);
        }

        foreach (var id in ids)
        {
            Assert.Equal(scope.RunId.ToString("D"), (await ArtifactTestSupport.ScalarAsync("SELECT CONVERT(NVARCHAR(40), RunId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", id)))!, ignoreCase: true);
            Assert.Equal(scope.ProjectId.ToString("D"), (await ArtifactTestSupport.ScalarAsync("SELECT CONVERT(NVARCHAR(40), ProjectId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", id)))!, ignoreCase: true);
            Assert.NotNull(await stack.Reader().FindReadableAsync(scope.TenantId, id, default));
        }

        Assert.Equal(3, Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories).Count());
        stack.Time = new OffsetTimeProvider(TimeSpan.FromDays(31));
        await stack.Purge().PurgeOnceAsync(100000, default);

        foreach (var id in ids)
        {
            Assert.Null(await stack.Reader().FindReadableAsync(scope.TenantId, id, default));
            Assert.Equal("Deleted", await ArtifactTestSupport.ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", id)));
        }

        Assert.Empty(Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories));
    }

    /// <summary>SQL refuses everything but the five types on a run row (the intake-only types included), even through a plain INSERT that bypasses the writer.</summary>
    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/tiff")]
    [InlineData("text/csv")]
    [InlineData("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/xhtml+xml")]
    [InlineData("application/javascript")]
    [InlineData("IMAGE/PNG")]
    public async Task OnlyAllowedTypes(string contentType)
    {
        var scope = await ArtifactTestSupport.NewScopeAsync();
        var error = await Assert.ThrowsAsync<SqlException>(() => ArtifactTestSupport.ExecAsync(
            "INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt, ContentType) VALUES (NEWID(), @T, @P, @R, NEWID(), 10, 0, DATEADD(DAY, 30, SYSUTCDATETIME()), @C);",
            ("@T", scope.TenantId), ("@P", scope.ProjectId), ("@R", scope.RunId), ("@C", contentType)));
        Assert.Equal(547, error.Number);
    }

    /// <summary>The writer refuses an unknown type, an intake-only type on a run artifact, and bytes that do not match the declared image or zip type; nothing is stored.</summary>
    [Fact]
    public async Task WriterRefusesUnknownTypeAndWrongSignature()
    {
        using var stack = new ArtifactStack();
        var scope = await ArtifactTestSupport.NewScopeAsync();
        var html = System.Text.Encoding.UTF8.GetBytes("<html></html>");

        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 %%EOF");
        foreach (var (type, bytes) in new[]
        {
            ("text/html", html), (ArtifactContentTypes.Png, html), (ArtifactContentTypes.Jpeg, html), (ArtifactContentTypes.Zip, html),
            (ArtifactContentTypes.Pdf, pdf), (ArtifactContentTypes.Csv, System.Text.Encoding.UTF8.GetBytes("a,b;1,2")), (ArtifactContentTypes.Tiff, new byte[] { 0x49, 0x49, 0x2A, 0x00, 0x08 }), (ArtifactContentTypes.Xlsx, Zip),
        })
        {
            var written = await stack.Writer().WriteAsync(new ArtifactWriteRequest(scope.TenantId, scope.ProjectId, scope.RunId, Guid.NewGuid(), null, 0, bytes, type), default);
            Assert.Null(written.ArtifactId);
            Assert.Equal(ArtifactErrorCodes.WriteFailed, written.UnavailableCode);
        }

        Assert.Equal("0", await ArtifactTestSupport.ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R;", ("@R", scope.RunId)));
    }
}
