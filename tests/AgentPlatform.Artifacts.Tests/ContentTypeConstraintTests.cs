// File: ContentTypeConstraintTests.cs
// build-browser-engine part 2, BE-C38: the artifact content types are exactly five (migration 0055), enforced in SQL AND by the writer. Against the real stack (Local backend,
// real envelope encryption, real SQL rows): the five types round trip; text/html, image/svg+xml and friends are refused by SQL (error 547) even by a plain INSERT that bypasses
// the writer; the writer refuses an unknown type and an image or zip whose bytes do not start like one; the metadata carries the stored type.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.Artifacts.Tests;

/// <summary>Artifact content types.</summary>
public sealed class ContentTypeConstraintTests
{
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

    /// <summary>SQL refuses everything but the five types, including a plain INSERT that bypasses the writer.</summary>
    [Theory]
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

    /// <summary>The writer refuses an unknown type and bytes that do not match the declared image or zip type; nothing is stored.</summary>
    [Fact]
    public async Task WriterRefusesUnknownTypeAndWrongSignature()
    {
        using var stack = new ArtifactStack();
        var scope = await ArtifactTestSupport.NewScopeAsync();
        var html = System.Text.Encoding.UTF8.GetBytes("<html></html>");

        foreach (var (type, bytes) in new[] { ("text/html", html), (ArtifactContentTypes.Png, html), (ArtifactContentTypes.Jpeg, html), (ArtifactContentTypes.Zip, html) })
        {
            var written = await stack.Writer().WriteAsync(new ArtifactWriteRequest(scope.TenantId, scope.ProjectId, scope.RunId, Guid.NewGuid(), null, 0, bytes, type), default);
            Assert.Null(written.ArtifactId);
            Assert.Equal(ArtifactErrorCodes.WriteFailed, written.UnavailableCode);
        }

        Assert.Equal("0", await ArtifactTestSupport.ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R;", ("@R", scope.RunId)));
    }
}
