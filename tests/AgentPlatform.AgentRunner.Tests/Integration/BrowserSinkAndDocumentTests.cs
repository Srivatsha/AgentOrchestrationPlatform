// File: BrowserSinkAndDocumentTests.cs
// build-browser-engine review 1 (B5b, S9): two Runner-side controls with recording doubles and no database.
//   BE-C34  RunnerArtifactSinkBinaryTests: the REAL RunnerArtifactSink.WriteBinaryAsync over a recording IArtifactWriter and a fake IRunAttributionReader: tenant and run come from the
//           scope, the project from the run's own attribution (never the caller), the content type and bytes pass through, the record count is 0.
//   S9      ReadDocumentContentTypeTests: read_document answers DOCUMENT_NOT_FOUND for zip, png and jpeg artifacts (a browser trace or screenshot) before any byte is read.

using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.LlmGateway.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The Runner's artifact sink for browser evidence (BE-C34).</summary>
public sealed class RunnerArtifactSinkBinaryTests
{
    /// <summary>A writer that records every request.</summary>
    private sealed class RecordingWriter : IArtifactWriter
    {
        /// <summary>Every request received.</summary>
        public List<ArtifactWriteRequest> Requests { get; } = new();

        /// <inheritdoc/>
        public Task<ArtifactWriteResult> WriteAsync(ArtifactWriteRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new ArtifactWriteResult(Guid.NewGuid(), null));
        }
    }

    /// <summary>A writer that always answers a quota code.</summary>
    private sealed class FailingWriter : IArtifactWriter
    {
        /// <inheritdoc/>
        public Task<ArtifactWriteResult> WriteAsync(ArtifactWriteRequest request, CancellationToken cancellationToken) => Task.FromResult(new ArtifactWriteResult(null, "TENANT_QUOTA"));
    }

    /// <summary>An attribution reader that answers one project and records who asked.</summary>
    private sealed class FakeAttribution : IRunAttributionReader
    {
        private readonly Guid _project;

        /// <summary>Creates the fake.</summary>
        /// <param name="project">The project every run belongs to.</param>
        public FakeAttribution(Guid project) => _project = project;

        /// <summary>The (tenant, run) pairs asked.</summary>
        public List<(Guid Tenant, Guid Run)> Asked { get; } = new();

        /// <inheritdoc/>
        public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken)
        {
            Asked.Add((tenantId, runId));
            return Task.FromResult(new RunAttribution(_project, null));
        }
    }

    /// <summary>BE-C34: tenant and run come from the scope, the project from the run's attribution, content type and bytes pass through, the record count is 0, the node key is the node id's key.</summary>
    [Fact]
    public async Task WriteBinaryUsesScopeAndAttribution()
    {
        var (tenant, run, tool, project) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var writer = new RecordingWriter();
        var attribution = new FakeAttribution(project);
        var sink = new RunnerArtifactSink(writer, attribution);
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };

        var result = await sink.WriteBinaryAsync(new ArtifactSinkScope(tenant, run, "node-3", tool), ArtifactContentTypes.Png, bytes, default);

        Assert.NotNull(result.ArtifactId);
        var request = Assert.Single(writer.Requests);
        Assert.Equal(tenant, request.TenantId);
        Assert.Equal(run, request.RunId);
        Assert.Equal(project, request.ProjectId);
        Assert.Equal(tool, request.ToolVersionId);
        Assert.Equal(ArtifactContentTypes.Png, request.ContentType);
        Assert.Equal(0, request.RecordCount);
        Assert.Equal(bytes, request.Plaintext);
        Assert.Equal(NodeKey.FromNodeId("node-3"), request.NodeKey);
        Assert.Equal((tenant, run), Assert.Single(attribution.Asked));
    }

    /// <summary>The writer's quota or backend code is returned, never thrown.</summary>
    [Fact]
    public async Task WriterCodeIsReturnedNotThrown()
    {
        var sink = new RunnerArtifactSink(new FailingWriter(), new FakeAttribution(Guid.NewGuid()));

        var result = await sink.WriteBinaryAsync(new ArtifactSinkScope(Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid()), ArtifactContentTypes.OctetStream, new byte[] { 1 }, default);

        Assert.Null(result.ArtifactId);
        Assert.Equal("TENANT_QUOTA", result.UnavailableCode);
    }
}

/// <summary>read_document never reads a browser trace or screenshot (S9).</summary>
public sealed class ReadDocumentContentTypeTests
{
    /// <summary>A content reader that finds one artifact and counts byte reads.</summary>
    private sealed class Reader : IArtifactContentReader
    {
        private readonly ArtifactMetadata _metadata;

        /// <summary>Creates the reader.</summary>
        /// <param name="metadata">The one artifact.</param>
        public Reader(ArtifactMetadata metadata) => _metadata = metadata;

        /// <summary>How many times the bytes were read.</summary>
        public int Reads { get; private set; }

        /// <inheritdoc/>
        public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken) => Task.FromResult<ArtifactMetadata?>(_metadata);

        /// <inheritdoc/>
        public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(new byte[] { 1, 2, 3 });
        }
    }

    /// <summary>An attribution reader answering one project.</summary>
    private sealed class Attribution : IRunAttributionReader
    {
        private readonly Guid _project;

        /// <summary>Creates the reader.</summary>
        /// <param name="project">The project.</param>
        public Attribution(Guid project) => _project = project;

        /// <inheritdoc/>
        public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken) => Task.FromResult(new RunAttribution(_project, null));
    }

    /// <summary>An extractor that counts calls and always says it is not a PDF.</summary>
    private sealed class Extractor : IPdfTextExtractor
    {
        /// <summary>How many extractions ran.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(PdfExtractionResult.Fail("NOT_A_PDF"));
        }
    }

    /// <summary>A result sink that stores nothing.</summary>
    private sealed class NoSink : IResultArtifactSink
    {
        /// <inheritdoc/>
        public Task<ArtifactSinkResult> WriteAsync(ArtifactSinkScope scope, byte[] document, int recordCount, CancellationToken cancellationToken) => Task.FromResult(new ArtifactSinkResult(null, "X"));
    }

    /// <summary>S9: zip, png and jpeg artifacts answer DOCUMENT_NOT_FOUND before a byte is read or extracted; octet-stream stays allowed (it reaches the extractor).</summary>
    /// <param name="contentType">The artifact's content type.</param>
    /// <param name="refused">True when the type must be refused.</param>
    [Theory]
    [InlineData("application/zip", true)]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("application/octet-stream", false)]
    public async Task BrowserEvidenceTypesAreNotDocuments(string contentType, bool refused)
    {
        var (tenant, project, run, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var now = DateTime.UtcNow;
        var metadata = new ArtifactMetadata(id, tenant, project, run, Guid.NewGuid(), null, "Committed", 10, 0, now, now.AddDays(1), now.AddDays(1), null, contentType);
        var reader = new Reader(metadata);
        var extractor = new Extractor();
        var runtime = new ReadDocumentRuntime(reader, new Attribution(project), extractor, new NoSink(), Options.Create(new DocumentReadingOptions()), NullLogger<ReadDocumentRuntime>.Instance);

        var outcome = await runtime.ReadAsync(new ReadDocumentCall(tenant, run, "node-1", Guid.NewGuid(), "{\"artifactId\":\"" + id.ToString("D") + "\"}"), default);

        Assert.False(outcome.IsOk);
        if (refused)
        {
            Assert.Equal(DocumentReadingCodes.DocumentNotFound, outcome.ErrorCode);
            Assert.Equal(0, reader.Reads);
            Assert.Equal(0, extractor.Calls);
        }
        else
        {
            Assert.Equal(1, reader.Reads);
            Assert.Equal(1, extractor.Calls);
        }
    }
}
