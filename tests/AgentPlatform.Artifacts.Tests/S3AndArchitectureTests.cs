// File: S3AndArchitectureTests.cs
// Tests of the S3 adapter against a FAKE IAmazonS3 (a DispatchProxy that keeps objects in memory; no real S3 or MinIO is used here: the
// opt-in MinIO test below runs only when AGENTPLATFORM_TEST_S3_ENDPOINT is set), of the S3 credential rules (C52), and the architecture
// rules of the artifact projects: only the S3 adapter references the AWS SDK, and no appsettings file in the repository carries key
// material (C52). The adapter test also drives the real writer, real encryption and real SQL rows, so the ciphertext-only claim (C38)
// is proved through the whole write path.

using System.Net;
using System.Reflection;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Artifacts.S3;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.Artifacts.Tests.ArtifactTestSupport;

namespace AgentPlatform.Artifacts.Tests;

/// <summary>A fact that is reported as Skipped, not Passed, when a named environment variable is not set (Q11).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FactWhenEnvironmentVariableAttribute : FactAttribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="variable">The variable that must be set and non-empty for the test to run.</param>
    public FactWhenEnvironmentVariableAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"Set {variable} to run this test against a real endpoint.";
        }
    }
}

/// <summary>An in-memory IAmazonS3 that records the requests the adapter makes.</summary>
public class FakeS3 : DispatchProxy
{
    /// <summary>When set, GetObjectAsync throws this exception (S2 tests).</summary>
    public Exception? FailWith { get; set; }

    /// <summary>Objects by key.</summary>
    public Dictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);

    /// <summary>Every put request seen.</summary>
    public List<PutObjectRequest> Puts { get; } = new();

    /// <summary>Creates the proxy and returns both views.</summary>
    /// <returns>The S3 interface and the recorder.</returns>
    public static (IAmazonS3 Client, FakeS3 Recorder) Create()
    {
        var proxy = Create<IAmazonS3, FakeS3>();
        return (proxy, (FakeS3)(object)proxy);
    }

    /// <inheritdoc/>
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case "PutObjectAsync":
                var put = (PutObjectRequest)args![0]!;
                using (var buffer = new MemoryStream())
                {
                    put.InputStream.CopyTo(buffer);
                    Objects[put.Key] = buffer.ToArray();
                }

                Puts.Add(put);
                return Completed(targetMethod, new PutObjectResponse());
            case "GetObjectAsync":
                var get = (GetObjectRequest)args![0]!;
                if (FailWith is not null)
                {
                    return Failed(targetMethod, FailWith);
                }

                if (!Objects.TryGetValue(get.Key, out var data))
                {
                    return Failed(targetMethod, new AmazonS3Exception("missing", ErrorType.Sender, "NoSuchKey", "req", HttpStatusCode.NotFound));
                }

                return Completed(targetMethod, new GetObjectResponse { ResponseStream = new MemoryStream(data), ContentLength = data.Length });
            case "DeleteObjectAsync":
                Objects.Remove(((DeleteObjectRequest)args![0]!).Key);
                return Completed(targetMethod, new DeleteObjectResponse());
            default:
                throw new NotSupportedException(targetMethod.Name);
        }
    }

    private static object Completed(MethodInfo method, object value) =>
        typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, new[] { value })!;

    private static object Failed(MethodInfo method, Exception exception) =>
        typeof(Task).GetMethod(nameof(Task.FromException), 1, new[] { typeof(Exception) })!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, new object[] { exception })!;
}

/// <summary>S3 adapter, credential and architecture tests.</summary>
public sealed class S3AndArchitectureTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    private static S3ArtifactOptions Options(string sse = "AES256", string? prefix = "artifacts") => new() { BucketName = "bucket-x", Prefix = prefix, ServerSideEncryption = sse };

    /// <summary>C38: through the real writer, encryption and SQL rows, the S3 object holds ciphertext only, the put carries the SSE header and the prefix, and the content reads back; delete removes the object.</summary>
    [Fact]
    public async Task S3Adapter_StoresCiphertextOnly_WithSseAndPrefix_AndRoundTrips()
    {
        var (client, recorder) = FakeS3.Create();
        var store = new S3ArtifactStore(client, Options(), "Production", NullLogger.Instance);
        using var stack = new ArtifactStack(store: store);
        var scope = await NewScopeAsync();

        var id = (await stack.Writer().WriteAsync(Request(scope, "S3-PLAINTEXT-MARKER"), default)).ArtifactId!.Value;

        var put = Assert.Single(recorder.Puts);
        Assert.Equal(ServerSideEncryptionMethod.AES256, put.ServerSideEncryptionMethod);
        Assert.Equal("bucket-x", put.BucketName);
        Assert.StartsWith($"artifacts/tenant/{scope.TenantId:D}/project/{scope.ProjectId:D}/run/{scope.RunId:D}/step/", put.Key, StringComparison.Ordinal);
        Assert.EndsWith($"/{id:D}.bin", put.Key, StringComparison.Ordinal);
        Assert.DoesNotContain("S3-PLAINTEXT-MARKER", Encoding.Latin1.GetString(recorder.Objects.Values.Single()), StringComparison.Ordinal);

        var row = (await stack.Reader().FindReadableAsync(scope.TenantId, id, default))!;
        Assert.Contains("S3-PLAINTEXT-MARKER", Encoding.UTF8.GetString(await stack.Reader().ReadPlaintextAsync(row, default)), StringComparison.Ordinal);

        await store.DeleteAsync(row.Key, default);
        Assert.Empty(recorder.Objects);
        Assert.Null(await store.GetAsync(row.Key, default));
        await store.DeleteAsync(row.Key, default);
    }

    /// <summary>The adapter refuses SSE None outside Development, an unknown SSE value and an unsafe prefix.</summary>
    [Fact]
    public void S3Adapter_ValidatesItsSettings()
    {
        var (client, _) = FakeS3.Create();
        Assert.Throws<InvalidOperationException>(() => new S3ArtifactStore(client, Options("None"), "Production", NullLogger.Instance));
        Assert.NotNull(new S3ArtifactStore(client, Options("None"), "Development", NullLogger.Instance));
        Assert.Throws<InvalidOperationException>(() => new S3ArtifactStore(client, Options("rot13"), "Development", NullLogger.Instance));
        foreach (var bad in new[] { "/abs", "a/../b", "a b", "a%2e" })
        {
            Assert.Throws<InvalidOperationException>(() => new S3ArtifactStore(client, Options(prefix: bad), "Development", NullLogger.Instance));
        }

        Assert.Throws<InvalidOperationException>(() => new S3ArtifactStore(client, new S3ArtifactOptions { BucketName = "" }, "Development", NullLogger.Instance));
    }

    /// <summary>C52: static keys are refused outside Development unless AllowStaticKeys is set; a partial pair is refused; Development accepts a pair.</summary>
    [Fact]
    public void S3CredentialSource_StaticKeysRefusedOutsideDevelopment()
    {
        var source = new ConfiguredArtifactCredentialSource();
        var keys = new S3ArtifactOptions { BucketName = "b", AccessKeyId = "test-id", SecretAccessKey = "test-secret" };

        Assert.Throws<InvalidOperationException>(() => source.GetCredentials(keys, "Production"));
        Assert.Throws<InvalidOperationException>(() => source.GetCredentials(keys, "Staging"));
        Assert.IsType<BasicAWSCredentials>(source.GetCredentials(keys, "Development"));
        keys.AllowStaticKeys = true;
        Assert.IsType<BasicAWSCredentials>(source.GetCredentials(keys, "Production"));
        Assert.Throws<InvalidOperationException>(() => source.GetCredentials(new S3ArtifactOptions { AccessKeyId = "only-id", AllowStaticKeys = true }, "Development"));
    }

    /// <summary>C52: only AgentPlatform.Artifacts.S3 references the AWS SDK (project files and package references across the solution).</summary>
    [Fact]
    public void OnlyS3AdapterReferencesAwsSdk()
    {
        var root = RepositoryRoot();
        var offenders = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"))
            .Where(p => File.ReadAllText(p).Contains("AWSSDK", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Equal(new[] { "AgentPlatform.Artifacts.S3.csproj" }, offenders);
        Assert.Contains("AgentPlatform.Artifacts.S3.csproj", File.ReadAllText(Path.Combine(root, "src", "Artifacts", "AgentPlatform.Artifacts.Infrastructure", "AgentPlatform.Artifacts.Infrastructure.csproj")));
    }

    /// <summary>C52: no appsettings file under src carries a non-empty key material or S3 key value; Domain and Application reference no storage SDK.</summary>
    [Fact]
    public void NoCommittedArtifactSecrets_AndCleanLayers()
    {
        var root = RepositoryRoot();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "appsettings*.json", SearchOption.AllDirectories).Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            using var json = System.Text.Json.JsonDocument.Parse(text, new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            if (!json.RootElement.TryGetProperty("Artifacts", out var artifacts))
            {
                continue;
            }

            Assert.False(HasNonEmptyValue(artifacts, "SecretAccessKey") || HasNonEmptyValue(artifacts, "AccessKeyId"), $"{file} holds an S3 key");
            if (artifacts.TryGetProperty("Encryption", out var encryption) && encryption.TryGetProperty("KeyEncryptionKeys", out var keys))
            {
                Assert.All(keys.EnumerateObject(), k => Assert.True(string.IsNullOrWhiteSpace(k.Value.GetString()), $"{file} holds key material"));
            }
        }

        foreach (var project in new[] { "AgentPlatform.Artifacts.Domain", "AgentPlatform.Artifacts.Application" })
        {
            var text = File.ReadAllText(Path.Combine(root, "src", "Artifacts", project, project + ".csproj"));
            Assert.DoesNotContain("AWSSDK", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Microsoft.Data.SqlClient", text, StringComparison.Ordinal);
        }
    }

    /// <summary>Opt-in: against a real S3-compatible endpoint (for example MinIO) named by AGENTPLATFORM_TEST_S3_ENDPOINT; reported as Skipped (never Passed) when the variable is not set (Q11).</summary>
    [FactWhenEnvironmentVariable("AGENTPLATFORM_TEST_S3_ENDPOINT")]
    public async Task S3Adapter_AgainstARealEndpoint_WhenConfigured()
    {
        var endpoint = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_S3_ENDPOINT")!;

        var options = new S3ArtifactOptions
        {
            BucketName = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_S3_BUCKET") ?? "artifact-tests",
            ServiceUrl = endpoint,
            ForcePathStyle = true,
            ServerSideEncryption = "None",
            AccessKeyId = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_S3_ACCESS_KEY"),
            SecretAccessKey = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_S3_SECRET_KEY"),
        };
        var store = new S3ArtifactStore(S3ClientFactory.Create(options, "Development", new ConfiguredArtifactCredentialSource()), options, "Development", NullLogger.Instance);
        var key = ArtifactKey.From(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await store.PutAsync(key, new byte[] { 1, 2, 3 }, default);
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.GetAsync(key, default));
        await store.DeleteAsync(key, default);
        Assert.Null(await store.GetAsync(key, default));
    }

    private static bool HasNonEmptyValue(System.Text.Json.JsonElement element, string name) =>
        element.ValueKind == System.Text.Json.JsonValueKind.Object
        && element.EnumerateObject().Any(p => (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())) || HasNonEmptyValue(p.Value, name));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
