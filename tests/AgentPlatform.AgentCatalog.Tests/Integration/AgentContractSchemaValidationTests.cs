// File: AgentContractSchemaValidationTests.cs
// Save-time and publish-time validation of an agent version's input and output schemas (ADR 0002), through the REAL catalog writer and the REAL SQL Server:
// the AP fixture schemas save and publish; a malformed schema, an unsupported keyword, a remote $ref, a secret-like schema, an oversized schema and an
// input schema that is not an object are each refused with the coded 400 shape (code AGENT_SCHEMA_INVALID, details with code, masked path and message) and
// never echo a submitted value; a blank schema means none; and publish re-validates what is stored.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Contract schema validation at save and publish; see the file header.</summary>
public sealed class AgentContractSchemaValidationTests
{
    /// <summary>A tenant with an author, an approver and one agent.</summary>
    private sealed record Rig(Guid TenantId, Actor Author, Actor Approver, Guid AgentId);

    /// <summary>Creates the rig.</summary>
    private static async Task<Rig> BuildAsync()
    {
        var tenantId = await CreateTenantAsync();
        var author = ActAs(tenantId, await CreateUserAsync(), AuthorCodes);
        var approver = ActAs(tenantId, await CreateUserAsync(), ApproverCodes);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, "contract " + Guid.NewGuid().ToString("N")[..8], null), default);
        return new Rig(tenantId, author, approver, agentId);
    }

    /// <summary>Saves a draft with the given schemas and returns the validation exception it raised, or fails the test when it did not raise one.</summary>
    private static async Task<AgentCatalogValidationException> RefusedAsync(Rig rig, string? input, string? output) =>
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            rig.Author.Agents.SaveDraftVersionAsync(rig.AgentId, AgentDraft() with { InputSchemaJson = input, OutputSchemaJson = output }, default));

    /// <summary>The Document Extractor and Validator fixture schemas save, publish and read back unchanged.</summary>
    [Fact]
    public async Task ApFixtureSchemas_SaveAndPublish()
    {
        var rig = await BuildAsync();
        var versionId = await rig.Author.Agents.SaveDraftVersionAsync(
            rig.AgentId, AgentDraft() with { InputSchemaJson = ApContractFixtures.ExtractorInput, OutputSchemaJson = ApContractFixtures.ExtractorOutput }, default);
        await PublishAgentAsync(rig.Approver, versionId);
        var version = await rig.Author.AgentReader.GetVersionAsync(rig.TenantId, versionId, default);
        Assert.Equal(ApContractFixtures.ExtractorInput, version!.InputSchemaJson);
        Assert.Equal(ApContractFixtures.ExtractorOutput, version.OutputSchemaJson);

        var validator = await rig.Author.Agents.SaveDraftVersionAsync(
            rig.AgentId, AgentDraft() with { InputSchemaJson = ApContractFixtures.ValidatorInput, OutputSchemaJson = ApContractFixtures.ValidatorOutput }, default);
        Assert.NotEqual(versionId, validator);
    }

    /// <summary>Schema-less drafts still save, and a blank schema text means no schema (stored as NULL).</summary>
    [Fact]
    public async Task NullAndBlankSchemas_MeanNoSchema()
    {
        var rig = await BuildAsync();
        var versionId = await rig.Author.Agents.SaveDraftVersionAsync(rig.AgentId, AgentDraft() with { InputSchemaJson = "  ", OutputSchemaJson = "" }, default);
        var version = await rig.Author.AgentReader.GetVersionAsync(rig.TenantId, versionId, default);
        Assert.Null(version!.InputSchemaJson);
        Assert.Null(version.OutputSchemaJson);
    }

    /// <summary>Text that is not JSON, or not a schema object, is refused with the coded shape and a path under the field.</summary>
    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"a\":5}}")]
    public async Task MalformedSchema_IsRefusedWithCodedShape(string schema)
    {
        var rig = await BuildAsync();
        var inputError = await RefusedAsync(rig, schema, null);
        Assert.Equal("AGENT_SCHEMA_INVALID", inputError.Code);
        Assert.NotNull(inputError.Details);
        Assert.All(inputError.Details!, d => Assert.StartsWith("InputSchemaJson", d.Path, StringComparison.Ordinal));
        Assert.Contains(inputError.Details!, d => d.Code == CatalogValidation.SchemaInvalidCode);

        var outputError = await RefusedAsync(rig, null, schema);
        Assert.All(outputError.Details!, d => Assert.StartsWith("OutputSchemaJson", d.Path, StringComparison.Ordinal));
    }

    /// <summary>An unsupported keyword and a remote reference are refused, naming the keyword path, on both schemas.</summary>
    [Theory]
    [InlineData("{\"type\":\"object\",\"patternProperties\":{}}", "$.patternProperties", "not supported")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"a\":{\"$ref\":\"https://evil.example/s.json\"}}}", "$.properties.a.$ref", "local references")]
    [InlineData("{\"type\":\"object\",\"$id\":\"https://evil.example/s\"}", "$.$id", "not supported")]
    public async Task UnsupportedKeywordOrRemoteRef_IsRefused(string schema, string path, string messagePart)
    {
        var rig = await BuildAsync();
        foreach (var error in new[] { await RefusedAsync(rig, schema, null), await RefusedAsync(rig, ApContractFixtures.ExtractorInput, schema) })
        {
            Assert.Contains(error.Details!, d => d.Path.EndsWith(path.TrimStart('$'), StringComparison.Ordinal) && d.Message.Contains(messagePart, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>A schema holding a secret-like value or property name is refused by the existing rule, reporting a masked path and never the value.</summary>
    [Theory]
    [InlineData("{\"type\":\"object\",\"properties\":{\"token\":{\"type\":\"string\",\"default\":\"Bearer abc123def456ghi789\"}}}")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"password\":{\"type\":\"string\"}}}")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"x\":{\"enum\":[\"AKIAABCDEFGHIJKLMNOP\"]}}}")]
    public async Task SecretLikeSchema_IsRefused_WithoutEchoingValues(string schema)
    {
        var rig = await BuildAsync();
        var error = await RefusedAsync(rig, schema, null);
        Assert.Contains(error.Details!, d => d.Code == CatalogValidation.SchemaSecretCode);
        var text = string.Join(" ", error.Details!.Select(d => d.Path + d.Message)) + error.Message;
        Assert.DoesNotContain("abc123def456ghi789", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", text, StringComparison.Ordinal);
    }

    /// <summary>A schema over the size cap is refused.</summary>
    [Fact]
    public async Task OversizedSchema_IsRefused()
    {
        var rig = await BuildAsync();
        var schema = "{\"type\":\"object\",\"description\":\"" + new string('x', 70_000) + "\"}";
        var error = await RefusedAsync(rig, schema, null);
        Assert.Contains(error.Details!, d => d.Message.Contains("larger than", StringComparison.Ordinal));
    }

    /// <summary>An input schema must be object-typed at its root; an output schema may be anything valid.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":\"string\"}")]
    [InlineData("{\"type\":[\"object\",\"null\"]}")]
    public async Task InputSchema_MustBeObjectTyped(string schema)
    {
        var rig = await BuildAsync();
        var error = await RefusedAsync(rig, schema, null);
        Assert.Contains(error.Details!, d => d.Code == CatalogValidation.SchemaRootCode && d.Path == "InputSchemaJson");

        var versionId = await rig.Author.Agents.SaveDraftVersionAsync(rig.AgentId, AgentDraft() with { OutputSchemaJson = schema }, default);
        Assert.NotEqual(Guid.Empty, versionId);
    }

    /// <summary>A bare true or false schema is refused for both schemas: the column stores only an object.</summary>
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task BareBooleanSchema_IsRefused(string schema)
    {
        var rig = await BuildAsync();
        Assert.Contains((await RefusedAsync(rig, schema, null)).Details!, d => d.Code == CatalogValidation.SchemaInvalidCode && d.Path == "InputSchemaJson");
        Assert.Contains((await RefusedAsync(rig, null, schema)).Details!, d => d.Code == CatalogValidation.SchemaInvalidCode && d.Path == "OutputSchemaJson");
    }

    /// <summary>Other draft problems are reported together with the schema problems in one coded 400.</summary>
    [Fact]
    public async Task SchemaProblems_AreReportedWithOtherDraftProblems()
    {
        var rig = await BuildAsync();
        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            rig.Author.Agents.SaveDraftVersionAsync(rig.AgentId, AgentDraft() with { SystemInstructions = " ", InputSchemaJson = "{}" }, default));
        Assert.Contains(ex.Details!, d => d.Code == "DRAFT_INVALID" && d.Message.Contains("SystemInstructions", StringComparison.Ordinal));
        Assert.Contains(ex.Details!, d => d.Code == CatalogValidation.SchemaRootCode);
    }

    /// <summary>Publish re-validates the stored schemas: a draft whose schema was changed behind the writer (direct SQL) to one the platform refuses cannot be published.</summary>
    [Fact]
    public async Task Publish_RevalidatesStoredSchemas()
    {
        var rig = await BuildAsync();
        var versionId = await rig.Author.Agents.SaveDraftVersionAsync(
            rig.AgentId, AgentDraft() with { InputSchemaJson = ApContractFixtures.ValidatorInput, OutputSchemaJson = ApContractFixtures.ValidatorOutput }, default);
        await ExecAsync(
            "UPDATE agents.AgentVersions SET OutputSchemaJson = @S WHERE AgentVersionId = @V;",
            ("@S", "{\"$ref\":\"https://evil.example/x\"}"), ("@V", versionId));

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishAgentAsync(rig.Approver, versionId));
        Assert.Equal("AGENT_SCHEMA_INVALID", ex.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND Status = 'Published';", ("@V", versionId)));
    }
}
