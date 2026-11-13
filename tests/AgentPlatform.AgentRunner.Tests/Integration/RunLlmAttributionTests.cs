// File: RunLlmAttributionTests.cs
// Real-database test of LLM usage attribution on the Runner path (build-llm-provider-settings): the real
// composed Runner container (AddAgentRunnerInfrastructureCore) with the real LlmGatewayClientAdapter, the
// real run attribution reader, key resolver, SQL key store (generated in-memory key-encryption key),
// per-request key handler and cost ledger; only the network to the provider is a capturing handler.
// It proves that a run's LLM call goes out with the RUN'S PROJECT key, and that the cost ledger row carries
// the run's project (its workflow's project), the starting user and the key reference; that a trigger run
// (no starter) records no user; and that an unknown run id, or a run id presented with another tenant, fails the call with no provider call.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HarnessModels = AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentRunner.Tests.Integration;

public sealed class RunLlmAttributionTests : IAsyncLifetime
{
    private const string ProjectKey = "sk-test-runner-project-0123456789";
    private const string DefaultKey = "sk-test-runner-default-0123456789";
    private const string AnthropicReply = "{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}";
    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly CapturingNetwork _network = new();
    private ServiceProvider _provider = null!;

    /// <summary>Replaces the network to the provider and records each request's key header.</summary>
    private sealed class CapturingNetwork : HttpMessageHandler
    {
        private readonly List<string?> _keys = new();

        public IReadOnlyList<string?> Keys { get { lock (_keys) { return _keys.ToList(); } } }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                _keys.Add(request.Headers.TryGetValues("x-api-key", out var values) ? values.Single() : null);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AnthropicReply, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>Builds the real Runner container: routing to Anthropic, a generated key-encryption key, a capturing network.</summary>
    public Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"llmattr-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ProviderId"] = "anthropic",
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ModelId"] = "claude-sonnet-5-5"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        AgentPlatform.AgentRunner.Infrastructure.DependencyInjection.AgentRunnerInfrastructureServiceCollectionExtensions.AddAgentRunnerInfrastructureCore(services, configuration);
        services.AddHttpClient<AnthropicMessagesLlmProviderClient>().ConfigurePrimaryHttpMessageHandler(() => _network);
        _provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        _provider.Dispose();
        return Task.CompletedTask;
    }

    private static async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> SeedTenantAsync()
    {
        var tenantId = Guid.NewGuid();
        await ExecuteAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@T, @N, 'us-dev', SYSUTCDATETIME());
              INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@T, 50, 50000000, 500);",
            ("@T", tenantId), ("@N", $"RunnerAttr {tenantId:N}"));
        return tenantId;
    }

    private static async Task<Guid> SeedProjectAsync(Guid tenantId)
    {
        var projectId = Guid.NewGuid();
        await ExecuteAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 'runner attribution', 1, @U, SYSUTCDATETIME());",
            ("@P", projectId), ("@T", tenantId), ("@N", $"runner-attr-{projectId:N}"), ("@U", DevUserId));
        return projectId;
    }

    private static async Task<Guid> SeedRunAsync(Guid tenantId, Guid projectId, Guid? startedBy)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecuteAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @N, 'runner attribution', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId)
              VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @S);",
            ("@W", workflowId), ("@T", tenantId), ("@N", $"runner-attr-{workflowId:N}"), ("@U", DevUserId), ("@P", projectId),
            ("@V", versionId), ("@R", runId), ("@D", $"runner-attr-{runId:N}"), ("@S", startedBy));
        return runId;
    }

    private static async Task<(Guid? ProjectId, Guid? UserId, Guid? KeyRef)> LedgerAsync(Guid runId)
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 1 ProjectId, UserId, ProviderKeyRef FROM observability.CostLedger WHERE RunId = @R ORDER BY RecordedAt DESC;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "no cost ledger row was written for the run");
        return (reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
    }

    private async Task<HarnessModels.LlmResponse> CallAsync(Guid runId, Guid tenantId) =>
        await _provider.GetRequiredService<ILlmClient>().CompleteAsync(
            new HarnessModels.LlmRequest(runId, "node1", tenantId, "hello", Array.Empty<string>(), new Dictionary<string, string>()),
            CancellationToken.None);

    /// <summary>A run's call uses the run's project key, and its ledger row carries project, starter and key reference.</summary>
    [Fact]
    public async Task RunCall_UsesProjectKey_AndLedgerRowCarriesProjectUserAndKeyRef()
    {
        var tenantId = await SeedTenantAsync();
        var projectId = await SeedProjectAsync(tenantId);
        var runId = await SeedRunAsync(tenantId, projectId, DevUserId);
        await using var scope = _provider.CreateAsyncScope();
        var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
        await keys.SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, DevUserId, CancellationToken.None);
        var projectMeta = await keys.SetAsync(new ProviderKeyScope(tenantId, projectId), "anthropic", ProjectKey, DevUserId, CancellationToken.None);

        var response = await CallAsync(runId, tenantId);

        Assert.Null(response.ErrorMessage);
        Assert.Equal(new[] { ProjectKey }, _network.Keys);
        var ledger = await LedgerAsync(runId);
        Assert.Equal(projectId, ledger.ProjectId);
        Assert.Equal(DevUserId, ledger.UserId);
        Assert.Equal(projectMeta.ProviderKeyId, ledger.KeyRef);
    }

    /// <summary>A trigger-started run (no starter) records its project but no user.</summary>
    [Fact]
    public async Task TriggerRun_RecordsProject_ButNoUser()
    {
        var tenantId = await SeedTenantAsync();
        var projectId = await SeedProjectAsync(tenantId);
        var runId = await SeedRunAsync(tenantId, projectId, startedBy: null);
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>()
            .SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, DevUserId, CancellationToken.None);

        await CallAsync(runId, tenantId);

        var ledger = await LedgerAsync(runId);
        Assert.Equal(projectId, ledger.ProjectId);
        Assert.Null(ledger.UserId);
        Assert.Equal(new[] { DefaultKey }, _network.Keys);
    }

    /// <summary>A run id presented with another tenant fails closed: no provider call is made, the exception carries no key or id.</summary>
    [Fact]
    public async Task RunIdWithAnotherTenant_FailsClosed_AndMakesNoProviderCall()
    {
        var tenantA = await SeedTenantAsync();
        var tenantB = await SeedTenantAsync();
        var projectA = await SeedProjectAsync(tenantA);
        var runOfA = await SeedRunAsync(tenantA, projectA, DevUserId);
        await using var scope = _provider.CreateAsyncScope();
        var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
        await keys.SetAsync(new ProviderKeyScope(tenantA, projectA), "anthropic", ProjectKey, DevUserId, CancellationToken.None);
        await keys.SetAsync(new ProviderKeyScope(tenantB, null), "anthropic", DefaultKey, DevUserId, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CallAsync(runOfA, tenantB));

        Assert.Empty(_network.Keys);
        Assert.DoesNotContain(runOfA.ToString(), ex.Message);
        Assert.DoesNotContain(ProjectKey, ex.Message);
    }

    /// <summary>A run id with no RunHistory row fails closed and makes no provider call.</summary>
    [Fact]
    public async Task UnknownRunId_FailsClosed_AndMakesNoProviderCall()
    {
        var tenantId = await SeedTenantAsync();
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>()
            .SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, DevUserId, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CallAsync(Guid.NewGuid(), tenantId));

        Assert.Empty(_network.Keys);
    }
}
