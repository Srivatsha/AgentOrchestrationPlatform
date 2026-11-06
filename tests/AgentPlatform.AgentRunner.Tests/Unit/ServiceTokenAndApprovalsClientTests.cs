// File: ServiceTokenAndApprovalsClientTests.cs
// The Runner's side of the Approvals contract (component-technical-specification.md section 22, C5) and
// the small pure pieces added for cancel/rejection, each exercised for real:
//   - ServiceTokenIssuer / ServiceTokenHandler: the token is a genuine, tenant-scoped, short-lived service
//     token; it cannot be minted without a tenant or a key; the key is NOT the Gateway's user-token key.
//   - HttpApprovalTaskServiceClient: create and cancel-for-run hit the right routes; resolving is not
//     something the Runner can do at all.
//   - RunEndClassifier: the C3 rejection rule, in isolation.
//   - WorkflowRunInput / WorkflowRunOutput: payloads recorded before this change (no cancel fields) still
//     deserialize, which is what lets runs started before the change replay.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using Xunit;

/// <summary>Service token, Approvals client and run-end classification tests.</summary>
public sealed class ServiceTokenAndApprovalsClientTests
{
    private const string Key = "c3ZjLWRldi1wbGFjZWhvbGRlci1rZXktbm90LWEtc2VjcmV0LTAwMDE=";

    private static ServiceTokenIssuer Issuer(string key = Key, TimeProvider? time = null) =>
        new(Options.Create(new ServiceAuthOptions { SigningKeyBase64 = key }), time ?? TimeProvider.System);

    // ---------------------------------------------------------------- the token

    /// <summary>A minted token is a service token scoped to exactly the requested tenant, signed with the service key, short-lived.</summary>
    [Fact]
    public void Mint_ProducesATenantScopedShortLivedServiceToken()
    {
        var tenant = Guid.NewGuid();

        var raw = Issuer().Mint(tenant);

        var parameters = new TokenValidationParameters
        {
            ValidIssuer = "agentplatform-agent-runner",
            ValidAudience = "agentplatform-approvals-service",
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(Key)),
            ValidateLifetime = true,
        };
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(raw, parameters, out var validated);
        Assert.Equal(tenant.ToString(), principal.FindFirst("tenant_id")!.Value);
        Assert.Equal("service", principal.FindFirst("token_use")!.Value);
        Assert.StartsWith("service:", principal.FindFirst("sub")!.Value, StringComparison.Ordinal);
        Assert.True(validated.ValidTo - validated.ValidFrom <= TimeSpan.FromMinutes(5));
    }

    /// <summary>A token cannot be minted without a real tenant or without a configured key.</summary>
    [Fact]
    public void Mint_RefusesAnEmptyTenantOrAMissingKey()
    {
        Assert.Throws<ArgumentException>(() => Issuer().Mint(Guid.Empty));
        Assert.Throws<InvalidOperationException>(() => Issuer(key: string.Empty).Mint(Guid.NewGuid()));
    }

    /// <summary>The service key and audience are not the Gateway's user-token key and audience (a leaked service token cannot be a user token, and vice versa).</summary>
    [Fact]
    public void ServiceKeyAndAudience_AreSeparateFromTheGatewayUserKey()
    {
        var gateway = ReadJson("src/AgentPlatform.WebApiGateway.Api/appsettings.Development.json");
        var worker = ReadJson("src/AgentPlatform.AgentRunner.Worker/appsettings.Development.json");
        var approvals = ReadJson("src/AgentPlatform.ApprovalsHitl.Api/appsettings.Development.json");

        var userKey = gateway.GetProperty("Jwt").GetProperty("SigningKeyBase64").GetString();
        var serviceKey = worker.GetProperty("ServiceAuth").GetProperty("SigningKeyBase64").GetString();

        Assert.NotEqual(userKey, serviceKey);
        Assert.Equal(serviceKey, approvals.GetProperty("ServiceAuth").GetProperty("SigningKeyBase64").GetString());
        Assert.Equal(userKey, approvals.GetProperty("Jwt").GetProperty("SigningKeyBase64").GetString());
        Assert.NotEqual(new ServiceAuthOptions().Audience, "agentplatform-console");
    }

    private static JsonElement ReadJson(string repoRelativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, repoRelativePath))).RootElement.Clone();
    }

    // ---------------------------------------------------------------- the handler and client

    private sealed class Recording : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public string? Body { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Json { get; set; } = "{}";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(Json, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private static (HttpApprovalTaskServiceClient Client, Recording Handler) Client()
    {
        var recording = new Recording();
        var tokenHandler = new ServiceTokenHandler(Issuer()) { InnerHandler = recording };
        return (new HttpApprovalTaskServiceClient(new HttpClient(tokenHandler) { BaseAddress = new Uri("http://approvals.test") }), recording);
    }

    /// <summary>A call made inside a tenant scope carries a service token for that tenant; one made outside any scope is refused before anything is sent.</summary>
    [Fact]
    public async Task Handler_AttachesATenantScopedToken_AndRefusesACallOutsideAScope()
    {
        var (client, handler) = Client();
        var tenant = Guid.NewGuid();
        handler.Json = $"{{\"approvalTaskId\":\"{Guid.NewGuid()}\"}}";

        using (ServiceCallScope.ForTenant(tenant))
        {
            await client.CreateAsync(new CreateApprovalTaskRequest(new RunId(Guid.NewGuid()), "Gate", "role:Approver", TimeSpan.FromMinutes(30)));
        }

        var bearer = handler.Last!.Headers.Authorization!;
        Assert.Equal("Bearer", bearer.Scheme);
        Assert.Equal(tenant.ToString(), new JwtSecurityTokenHandler().ReadJwtToken(bearer.Parameter).Claims.Single(c => c.Type == "tenant_id").Value);

        handler.Last = null!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CancelForRunAsync(new RunId(Guid.NewGuid())));
    }

    /// <summary>Create posts the wire shape the Approvals API binds, with the SLA in whole minutes.</summary>
    [Fact]
    public async Task Client_Create_PostsTheContract()
    {
        var (client, handler) = Client();
        var created = Guid.NewGuid();
        handler.Json = $"{{\"approvalTaskId\":\"{created}\"}}";
        var run = Guid.NewGuid();

        ApprovalTaskId id;
        using (ServiceCallScope.ForTenant(Guid.NewGuid()))
        {
            id = await client.CreateAsync(new CreateApprovalTaskRequest(new RunId(run), "Gate", "role:Approver", TimeSpan.FromMinutes(45)));
        }

        Assert.Equal(created, id.Value);
        Assert.Equal("/api/v1/approval-tasks", handler.Last!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Post, handler.Last.Method);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(run, body.RootElement.GetProperty("runId").GetGuid());
        Assert.Equal(45, body.RootElement.GetProperty("slaWindowMinutes").GetInt32());
    }

    /// <summary>Cancel-for-run posts to its own route and reports how many tasks were closed; a server error surfaces rather than reading as "closed zero".</summary>
    [Fact]
    public async Task Client_CancelForRun_ReportsClosed_AndSurfacesFailures()
    {
        var (client, handler) = Client();
        handler.Json = "{\"closed\":3}";

        int closed;
        using (ServiceCallScope.ForTenant(Guid.NewGuid()))
        {
            closed = await client.CancelForRunAsync(new RunId(Guid.NewGuid()));
            Assert.Equal("/api/v1/approval-tasks/cancel-for-run", handler.Last!.RequestUri!.AbsolutePath);

            handler.Status = HttpStatusCode.Unauthorized;
            await Assert.ThrowsAsync<HttpRequestException>(() => client.CancelForRunAsync(new RunId(Guid.NewGuid())));
        }

        Assert.Equal(3, closed);
    }

    /// <summary>The Runner cannot resolve a task - there is no code path from it to the resolve route.</summary>
    [Fact]
    public async Task Client_Resolve_IsNotSupported_AndSendsNothing()
    {
        var (client, handler) = Client();

        await Assert.ThrowsAsync<NotSupportedException>(() => client.ResolveAsync(new ApprovalTaskId(Guid.NewGuid()), ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null));

        Assert.Null(handler.Last);
    }

    // ---------------------------------------------------------------- run end classification (C3)

    private static NodeResult Approval(string decision) =>
        NodeResult.Succeeded("Gate", JsonSerializer.Serialize(new { decision }), "resolved");

    /// <summary>Only a Succeeded approval node whose output says Rejected counts as a rejection.</summary>
    [Theory]
    [InlineData("approval.human", "Rejected", true)]
    [InlineData("approval.human", "rejected", true)]
    [InlineData("approval.human", "Approved", false)]
    [InlineData("decision", "Rejected", false)]
    public void IsRejectedApproval_OnlyForARejectedApprovalNode(string nodeType, string decision, bool expected) =>
        Assert.Equal(expected, RunEndClassifier.IsRejectedApproval(nodeType, Approval(decision)));

    /// <summary>A failed approval node, or one with no or unreadable output, is never a rejection.</summary>
    [Fact]
    public void IsRejectedApproval_FalseForFailedMissingOrMalformedOutput()
    {
        Assert.False(RunEndClassifier.IsRejectedApproval(HumanApprovalNodeExecutor.NodeType, NodeResult.Failed("Gate", NodeErrorCategory.Transient, "boom")));
        Assert.False(RunEndClassifier.IsRejectedApproval(HumanApprovalNodeExecutor.NodeType, NodeResult.Succeeded("Gate", null, "x")));
        Assert.False(RunEndClassifier.IsRejectedApproval(HumanApprovalNodeExecutor.NodeType, NodeResult.Succeeded("Gate", "{not json", "x")));
    }

    /// <summary>The run ends Cancelled for a rejection only when the path finished at a failing terminal node.</summary>
    [Theory]
    [InlineData(true, NodeOutcome.Failed, true, RunEndClassifier.ApprovalRejected)]
    [InlineData(true, NodeOutcome.Succeeded, true, null)]
    [InlineData(true, NodeOutcome.Failed, false, null)]
    [InlineData(false, NodeOutcome.Failed, true, null)]
    public void ClassifyRejection_RequiresRejectionAndAFailedTerminalEnd(bool rejected, NodeOutcome outcome, bool terminal, string? expected) =>
        Assert.Equal(expected, RunEndClassifier.ClassifyRejection(rejected, outcome, terminal));

    // ---------------------------------------------------------------- replay of runs started before the change

    /// <summary>A run input recorded before this change (no cancellation fields) deserializes with them off.</summary>
    [Fact]
    public void WorkflowRunInput_FromBeforeTheChange_StillDeserializes()
    {
        var old = "{\"WorkflowVersionId\":\"" + Guid.NewGuid() + "\",\"InputPayloadJson\":\"{}\",\"Depth\":0}";

        var input = JsonSerializer.Deserialize<WorkflowRunInput>(old, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(input);
        Assert.False(input!.CancellationAware);
    }

    /// <summary>A run output recorded before this change deserializes as not cancelled, with no reason.</summary>
    [Fact]
    public void WorkflowRunOutput_FromBeforeTheChange_StillDeserializes()
    {
        var old = "{\"FinalNodeId\":\"end\",\"Succeeded\":true,\"OutputSummary\":\"ok\",\"OutputPayloadJson\":null}";

        var output = JsonSerializer.Deserialize<WorkflowRunOutput>(old, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(output);
        Assert.False(output!.Cancelled);
        Assert.Null(output.CancelReason);
    }
}
