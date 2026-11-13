// File: AssetsControllerTests.cs
// Added 2026-11-07 (build-console-module-fixes, G11 and G14). Controller-level unit tests for the
// AssetsController write path against a recording fake writer/creator: invalid input (missing
// Integer, missing Bool, invalid or empty Json, AssetInvalidInputException) maps to 400 and never
// reaches a writer with a silent default; CreateOnly selects the no-overwrite creator and a taken name
// maps to 409; an edit (CreateOnly absent) uses upsert; 403 and 404 mappings stay intact.

using System.Text.Json;
using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Api.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Controller-level unit tests for AssetsController's Upsert action - see this file's header.</summary>
public sealed class AssetsControllerTests
{
    /// <summary>Records which writer path was called; optionally throws a configured exception.</summary>
    private sealed class RecordingAssets : IAssetWriter, IAssetCreator, IAssetManagementReader
    {
        /// <summary>The ordered names of every port method the controller invoked, so a test can assert which path was taken.</summary>
        public List<string> Calls { get; } = new();

        /// <summary>When set, every recorded call returns a faulted task carrying this exception, to exercise the controller's error mapping.</summary>
        public Exception? Throw { get; set; }

        /// <summary>The value passed to the most recent UpsertIntegerAsync call, or null if none was made.</summary>
        public long? LastInteger { get; private set; }

        /// <summary>Appends the call name to <see cref="Calls"/> and returns a completed task, or a faulted task with <see cref="Throw"/> when it is set.</summary>
        private Task Record(string call)
        {
            Calls.Add(call);
            return Throw is null ? Task.CompletedTask : Task.FromException(Throw);
        }

        /// <summary>The isSecret and value of the most recent secret-aware Text call.</summary>
        public (bool? IsSecret, string? Value)? LastText { get; private set; }

        /// <summary>Records an UpsertText call with the secret flag.</summary>
        public Task UpsertTextAsync(string name, Guid? projectId, string? value, bool? isSecret)
        {
            LastText = (isSecret, value);
            return Record("UpsertText");
        }

        /// <summary>Records a CreateText call with the secret flag.</summary>
        public Task CreateTextAsync(string name, Guid? projectId, string? value, bool? isSecret)
        {
            LastText = (isSecret, value);
            return Record("CreateText");
        }

        /// <summary>Records an UpsertText call.</summary>
        public Task UpsertTextAsync(string name, Guid? projectId, string value) => Record("UpsertText");

        /// <summary>Stores the value in <see cref="LastInteger"/> and records an UpsertInteger call.</summary>
        public Task UpsertIntegerAsync(string name, Guid? projectId, long value)
        {
            LastInteger = value;
            return Record("UpsertInteger");
        }

        /// <summary>Records an UpsertBool call.</summary>
        public Task UpsertBoolAsync(string name, Guid? projectId, bool value) => Record("UpsertBool");

        /// <summary>Records an UpsertJson call.</summary>
        public Task UpsertJsonAsync(string name, Guid? projectId, JsonDocument value) => Record("UpsertJson");

        /// <summary>Records an UpsertCredential call.</summary>
        public Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName) => Record("UpsertCredential");

        /// <summary>Records a Delete call.</summary>
        public Task DeleteAsync(string name, Guid? projectId) => Record("Delete");

        /// <summary>Records a CreateText call.</summary>
        public Task CreateTextAsync(string name, Guid? projectId, string value) => Record("CreateText");

        /// <summary>Records a CreateInteger call.</summary>
        public Task CreateIntegerAsync(string name, Guid? projectId, long value) => Record("CreateInteger");

        /// <summary>Records a CreateBool call.</summary>
        public Task CreateBoolAsync(string name, Guid? projectId, bool value) => Record("CreateBool");

        /// <summary>Records a CreateJson call.</summary>
        public Task CreateJsonAsync(string name, Guid? projectId, JsonDocument value) => Record("CreateJson");

        /// <summary>Records a CreateCredential call.</summary>
        public Task CreateCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName) => Record("CreateCredential");

        /// <summary>Returns an empty list; listing is not exercised by these tests.</summary>
        public Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null) => Task.FromResult<IReadOnlyList<AssetSummary>>(Array.Empty<AssetSummary>());
    }

    /// <summary>Builds a controller whose three ports are all the one recording fake.</summary>
    private static (AssetsController Controller, RecordingAssets Assets) Build()
    {
        var assets = new RecordingAssets();
        var tenant = new FakeTenantContextAccessor();
        var http = new DeferredHttpContextAccessor();
        var controller = new AssetsController(assets, assets, assets, ProjectAccessTestHelpers.AllowAll(tenant, http))
        {
            ControllerContext = ControllerTestHelpers.BuildContext(tenant),
        };
        http.HttpContext = controller.ControllerContext.HttpContext;
        return (controller, assets);
    }

    /// <summary>Builds a request with only the fields a test cares about.</summary>
    private static UpsertAssetRequest Req(string type, long? integer = null, bool? boolean = null, string? json = null, string? target = null, string? scope = null, bool? createOnly = null) =>
        new("n", null, type, "t", integer, boolean, json, target, scope, createOnly);

    /// <summary>Asserts the result is a ProblemDetails with the expected status.</summary>
    private static void AssertStatus(IActionResult result, int status)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(status, obj.StatusCode);
    }

    /// <summary>isSecret on a non-Text type is a 400 in the standard problem shape, and never reaches a writer.</summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Bool")]
    [InlineData("Json")]
    [InlineData("Credential")]
    public async Task Upsert_IsSecretOnANonTextType_Returns400_AndNeverWrites(string type)
    {
        var (controller, assets) = Build();

        var result = await controller.Upsert(new UpsertAssetRequest("n", null, type, null, 1, true, "{}", "t", "s", IsSecret: true));

        AssertStatus(result, 400);
        Assert.Empty(assets.Calls);
    }

    /// <summary>A secret Text request passes the flag and the value through exactly as sent, and an omitted value stays null (keep the stored one).</summary>
    [Fact]
    public async Task Upsert_SecretText_PassesTheFlagAndAnOmittedValueAsNull_AndAMissingFlagAsNull()
    {
        var (controller, assets) = Build();

        Assert.IsType<NoContentResult>(await controller.Upsert(new UpsertAssetRequest("n", null, "Text", "v", null, null, null, null, null, IsSecret: true)));
        Assert.Equal(((bool?)true, "v"), assets.LastText);

        Assert.IsType<NoContentResult>(await controller.Upsert(new UpsertAssetRequest("n", null, "Text", null, null, null, null, null, null, IsSecret: true)));
        Assert.Equal(((bool?)true, (string?)null), assets.LastText);

        Assert.IsType<NoContentResult>(await controller.Upsert(new UpsertAssetRequest("n", null, "Text", null, null, null, null, null, null)));
        // A missing isSecret is passed on as null (keep the stored flag); only an explicit false is false.
        Assert.Equal(((bool?)null, (string?)null), assets.LastText);

        Assert.IsType<NoContentResult>(await controller.Upsert(new UpsertAssetRequest("n", null, "Text", "plain-value", null, null, null, null, null, IsSecret: false)));
        Assert.Equal(((bool?)false, "plain-value"), assets.LastText);
    }

    /// <summary>A refusal from the store (flag off without a value) is the standard 400.</summary>
    [Fact]
    public async Task Upsert_SecretRuleViolation_Maps400()
    {
        var (controller, assets) = Build();
        assets.Throw = new AssetInvalidInputException("A secret asset needs a new value before it can stop being secret.");

        AssertStatus(await controller.Upsert(new UpsertAssetRequest("n", null, "Text", null, null, null, null, null, null, IsSecret: false)), 400);
    }

    /// <summary>A missing Integer value is a 400, not a saved 0.</summary>
    [Fact]
    public async Task Upsert_IntegerWithoutValue_Returns400_AndNeverWrites()
    {
        var (controller, assets) = Build();

        AssertStatus(await controller.Upsert(Req("Integer")), 400);

        Assert.Empty(assets.Calls);
    }

    /// <summary>A missing Bool value is a 400, not a silent false.</summary>
    [Fact]
    public async Task Upsert_BoolWithoutValue_Returns400_AndNeverWrites()
    {
        var (controller, assets) = Build();

        AssertStatus(await controller.Upsert(Req("Bool")), 400);

        Assert.Empty(assets.Calls);
    }

    /// <summary>Invalid, empty and missing Json are a 400, never an unhandled JsonException or a silent {}.</summary>
    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Upsert_InvalidJson_Returns400_AndNeverWrites(string? json)
    {
        var (controller, assets) = Build();

        AssertStatus(await controller.Upsert(Req("Json", json: json)), 400);

        Assert.Empty(assets.Calls);
    }

    /// <summary>The service's invalid-input exception (blank name or credential part) maps to 400.</summary>
    [Fact]
    public async Task Upsert_ServiceThrowsInvalidInput_Returns400()
    {
        var (controller, assets) = Build();
        assets.Throw = new AssetInvalidInputException("A credential asset needs both a target type and a scope name.");

        AssertStatus(await controller.Upsert(Req("Credential", target: "", scope: "")), 400);
    }

    /// <summary>A taken name on the create path maps to 409.</summary>
    [Fact]
    public async Task Upsert_CreateOnlyAndNameTaken_Returns409()
    {
        var (controller, assets) = Build();
        assets.Throw = new AssetAlreadyExistsException("n", null);

        AssertStatus(await controller.Upsert(Req("Text", createOnly: true)), 409);

        Assert.Equal(new[] { "CreateText" }, assets.Calls);
    }

    /// <summary>CreateOnly absent is an edit and uses upsert, never the creator.</summary>
    [Fact]
    public async Task Upsert_WithoutCreateOnly_UsesUpsert_Returns204()
    {
        var (controller, assets) = Build();

        var result = await controller.Upsert(Req("Integer", integer: 7));

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(new[] { "UpsertInteger" }, assets.Calls);
        Assert.Equal(7, assets.LastInteger);
    }

    /// <summary>CreateOnly true dispatches each type to its Create method.</summary>
    [Theory]
    [InlineData("Text", "CreateText")]
    [InlineData("Bool", "CreateBool")]
    [InlineData("Json", "CreateJson")]
    [InlineData("Credential", "CreateCredential")]
    public async Task Upsert_CreateOnly_DispatchesToCreator(string type, string expectedCall)
    {
        var (controller, assets) = Build();

        var result = await controller.Upsert(Req(type, boolean: true, json: "{}", target: "Database", scope: "s", createOnly: true));

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(new[] { expectedCall }, assets.Calls);
    }

    /// <summary>Authorization and unknown-project mappings are unchanged.</summary>
    [Fact]
    public async Task Upsert_AuthorizationAndProjectNotFound_Map403And404()
    {
        var (controller, assets) = Build();

        assets.Throw = new AssetAuthorizationException(Guid.NewGuid(), Guid.NewGuid());
        AssertStatus(await controller.Upsert(Req("Text")), 403);

        assets.Throw = new AssetProjectNotFoundException();
        AssertStatus(await controller.Upsert(Req("Text")), 404);
    }
}
