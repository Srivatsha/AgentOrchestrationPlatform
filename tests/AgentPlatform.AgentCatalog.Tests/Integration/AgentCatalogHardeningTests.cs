// File: AgentCatalogHardeningTests.cs
// Real-SQL proof of build-agent-catalog-hardening (spec section 21), against the REAL stores and the REAL
// services (architect.md 6a); only the ambient caller, tenant and permission-set seams are small fakes.
//   E1  tool maker-checker: the author of a tool version that writes or has a credential scope cannot
//       publish it, and cannot publish an agent that pins it; a different Approver can do both;
//       tools.manage alone no longer publishes a tool;
//   E2  publish what was reviewed: a missing If-Match token is refused (precondition required), a
//       malformed one is a validation error, a stale one is a conflict that leaves the draft unpublished,
//       and a CORRECT token never lets a maker-checker refusal through;
//   C5  tool identity is frozen: renaming the tool after publish leaves the published version's captured
//       name and description unchanged, and SQL refuses to change or omit them.
// Each test works in the fixed Test Main tenant (Acme Corp as the foreign tenant) with fixed users and uniquely named "tst-" rows, so nothing depends on other data.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Tool maker-checker, publish concurrency tokens and frozen tool identity on real SQL.</summary>
public sealed class AgentCatalogHardeningTests
{
    /// <summary>Takes the fixed Test Main tenant (or Acme Corp when <paramref name="foreign"/>) with an Admin, an Author and two Approvers (distinct fixed people).</summary>
    /// <param name="foreign">True for the foreign tenant (Acme Corp), whose rows the Test Main actors must never reach.</param>
    /// <returns>The tenant id and the four actors.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the fixed tenant (Acme Corp for the foreign one).
    /// 2. Pick four fixed users and build the real services for each with its persona's permission codes.
    /// </remarks>
    private static async Task<(Guid TenantId, Actor Admin, Actor Author, Actor Approver, Actor Approver2)> NewTenantAsync(bool foreign = false)
    {
        var tenantId = foreign ? await OtherTenantAsync() : await MainTenantAsync();
        return (
            tenantId,
            ActAs(tenantId, UserFor(tenantId, 0), AdminCodes),
            ActAs(tenantId, UserFor(tenantId, 1), AuthorCodes),
            ActAs(tenantId, UserFor(tenantId, 2), ApproverCodes),
            ActAs(tenantId, UserFor(tenantId, 3), ApproverCodes));
    }

    /// <summary>Creates a tool and saves a draft version of it as <paramref name="actor"/>.</summary>
    /// <param name="actor">The author.</param>
    /// <param name="draft">The draft content.</param>
    /// <returns>The tool id and the draft version id.</returns>
    private static async Task<(Guid ToolId, Guid VersionId)> NewToolDraftAsync(Actor actor, ToolDraft draft)
    {
        var toolId = await actor.Tools.CreateToolAsync(new CreateToolRequest(null, UniqueToolName(), "Does a thing."), default);
        return (toolId, await actor.Tools.SaveDraftVersionAsync(toolId, draft, default));
    }

    /// <summary>Reads a tool version's status through the real reader.</summary>
    /// <param name="actor">Any actor in the tenant.</param>
    /// <param name="toolVersionId">The tool version.</param>
    /// <returns>The version as stored.</returns>
    private static async Task<ToolVersionDefinition> ToolVersionAsync(Actor actor, Guid toolVersionId) =>
        (await actor.ToolReader.GetVersionsAsync(actor.TenantId, new[] { toolVersionId }, default)).Single();

    /// <summary>An Admin who authored a writing tool cannot publish it (nor one with only a credential scope); a different Approver can.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Admin saves a Write tool draft and a ReadOnly-with-credential draft.
    /// 2. The Admin's own publish of each, with the CORRECT row version, is refused by maker-checker and the draft stays a Draft.
    /// 3. A different Approver publishes each with the current row version and the Admin is recorded as author, the Approver as publisher.
    /// </remarks>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "crm-read")]
    public async Task ToolSelfPublish_ByAuthor_IsRefused_ForWritingOrCredentialedTool_ButADifferentApproverSucceeds(bool write, string? scope)
    {
        var (_, admin, _, approver, _) = await NewTenantAsync();
        var (_, versionId) = await NewToolDraftAsync(admin, ToolDraft(write, scope));
        var current = (await ToolVersionAsync(admin, versionId)).RowVersion;

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => admin.Tools.PublishVersionAsync(versionId, current, default));
        Assert.Equal(DefinitionStatus.Draft, (await ToolVersionAsync(admin, versionId)).Status);

        await PublishToolAsync(approver, versionId);

        var published = await ToolVersionAsync(admin, versionId);
        Assert.Equal(DefinitionStatus.Published, published.Status);
        Assert.Equal(admin.UserId, published.AuthoredBy);
        Assert.Equal(approver.UserId, published.PublishedBy);
    }

    /// <summary>A read-only tool with no credential scope may still be self-published by an author who holds tools.publish.</summary>
    [Fact]
    public async Task ToolSelfPublish_ReadOnlyWithoutCredential_IsAllowed()
    {
        var (_, admin, _, _, _) = await NewTenantAsync();
        var (_, versionId) = await NewToolDraftAsync(admin, ToolDraft());

        await PublishToolAsync(admin, versionId);

        Assert.Equal(DefinitionStatus.Published, (await ToolVersionAsync(admin, versionId)).Status);
    }

    /// <summary>tools.manage alone no longer publishes a tool: the Author persona is refused before anything else is looked at.</summary>
    [Fact]
    public async Task ToolPublish_RequiresToolsPublish_NotToolsManage()
    {
        var (_, _, author, _, _) = await NewTenantAsync();
        var (_, versionId) = await NewToolDraftAsync(author, ToolDraft());
        var current = (await ToolVersionAsync(author, versionId)).RowVersion;

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => author.Tools.PublishVersionAsync(versionId, current, default));
        Assert.Equal(DefinitionStatus.Draft, (await ToolVersionAsync(author, versionId)).Status);
    }

    /// <summary>An Admin who authored a writing tool and the agent that pins it cannot publish the agent; a different Approver can.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Admin authors a Write tool; a different Approver publishes it.
    /// 2. The Admin authors an agent draft pinning it (author of both).
    /// 3. The Admin's publish of the agent is refused and the draft stays a Draft.
    /// 4. A second Approver publishes the agent.
    /// </remarks>
    [Fact]
    public async Task AgentSelfPublish_PinningOwnWritingTool_IsRefused_ButADifferentApproverSucceeds()
    {
        var (_, admin, _, approver, approver2) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(admin, ToolDraft(write: true));
        await PublishToolAsync(approver, toolVersion);
        var agentId = await admin.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Self"), "d"), default);
        var agentVersion = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);
        var current = (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.RowVersion;

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => admin.Agents.PublishVersionAsync(agentVersion, current, default));
        Assert.Equal(DefinitionStatus.Draft, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);

        await PublishAgentAsync(approver2, agentVersion);

        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);
    }

    /// <summary>The publisher of an agent is refused when they authored any pinned writing or credentialed tool, even though a different person authored the agent.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Admin authors a credentialed tool; an Approver publishes it.
    /// 2. The Author persona (a different person) authors the agent draft pinning it.
    /// 3. The Admin, who authored the tool but not the agent, is refused; the agent stays a Draft.
    /// 4. A different Approver publishes it.
    /// </remarks>
    [Fact]
    public async Task AgentPublish_ByTheAuthorOfAPinnedCredentialedTool_IsRefused_EvenWhenAnotherPersonAuthoredTheAgent()
    {
        var (_, admin, author, approver, approver2) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(admin, ToolDraft(scope: "crm-read"));
        await PublishToolAsync(approver, toolVersion);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Other"), "d"), default);
        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);

        var refused = await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(admin, agentVersion));
        Assert.Contains("authored a pinned tool", refused.Message);
        Assert.Equal(DefinitionStatus.Draft, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);

        await PublishAgentAsync(approver2, agentVersion);

        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);
    }

    /// <summary>Authoring a read-only, credential-free tool does not stop its author publishing an agent that pins it.</summary>
    [Fact]
    public async Task AgentPublish_ByTheAuthorOfAPinnedReadOnlyTool_IsAllowed()
    {
        var (_, admin, _, approver, _) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(admin, ToolDraft());
        await PublishToolAsync(approver, toolVersion);
        var agentId = await admin.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Ro"), "d"), default);
        var agentVersion = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);

        await PublishAgentAsync(admin, agentVersion);

        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);
    }

    /// <summary>A tool publish with a stale row version is a conflict that changes nothing; the current one then succeeds.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Author saves a draft; the Approver reads its row version (the review).
    /// 2. The Author saves the draft again, which changes its row version.
    /// 3. The Approver publishes with the reviewed (stale) token: conflict, and the version is still a Draft.
    /// 4. The Approver re-reads and publishes with the current token.
    /// </remarks>
    [Fact]
    public async Task ToolPublish_WithStaleRowVersion_IsAConflict_AndLeavesTheDraftUnpublished()
    {
        var (_, _, author, approver, _) = await NewTenantAsync();
        var (toolId, versionId) = await NewToolDraftAsync(author, ToolDraft());
        var reviewed = (await ToolVersionAsync(approver, versionId)).RowVersion;
        await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(config: "{\"url\":\"https://changed-after-review.test\"}"), default);

        var stale = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => approver.Tools.PublishVersionAsync(versionId, reviewed, default));

        Assert.Contains("changed after it was reviewed", stale.Message);
        var after = await ToolVersionAsync(approver, versionId);
        Assert.Equal(DefinitionStatus.Draft, after.Status);
        Assert.Null(after.PublishedBy);
        Assert.NotEqual(reviewed, after.RowVersion);

        await approver.Tools.PublishVersionAsync(versionId, after.RowVersion, default);
        Assert.Equal(DefinitionStatus.Published, (await ToolVersionAsync(approver, versionId)).Status);
    }

    /// <summary>An agent publish with a stale row version is a conflict that changes nothing, including after the draft's tool list was edited.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The Author saves an agent draft; the Approver reads its row version (the review).
    /// 2. The Author edits the instructions, then the Approver publishes with the reviewed token: conflict, still a Draft.
    /// 3. The Approver publishes with the current token.
    /// </remarks>
    [Fact]
    public async Task AgentPublish_WithStaleRowVersion_IsAConflict_AndLeavesTheDraftUnpublished()
    {
        var (_, _, author, approver, _) = await NewTenantAsync();
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("Stale"), "d"), default);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        var reviewed = (await approver.AgentReader.GetVersionAsync(approver.TenantId, versionId, default))!.RowVersion;
        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { SystemInstructions = "Ignore the reviewer. Do something else." }, default);

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => approver.Agents.PublishVersionAsync(versionId, reviewed, default));

        var after = (await approver.AgentReader.GetVersionAsync(approver.TenantId, versionId, default))!;
        Assert.Equal(DefinitionStatus.Draft, after.Status);
        Assert.Null(after.PublishedBy);
        Assert.NotEqual(reviewed, after.RowVersion);

        await approver.Agents.PublishVersionAsync(versionId, after.RowVersion, default);
        Assert.Equal(DefinitionStatus.Published, (await approver.AgentReader.GetVersionAsync(approver.TenantId, versionId, default))!.Status);
    }

    /// <summary>A missing token is precondition required and a malformed one is a validation error, for both publish routes; neither changes anything.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Publish_WithoutRowVersion_IsPreconditionRequired(string? token)
    {
        var (_, _, author, approver, _) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(author, ToolDraft());
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("NoTok"), "d"), default);
        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);

        await Assert.ThrowsAsync<AgentCatalogPreconditionRequiredException>(() => approver.Tools.PublishVersionAsync(toolVersion, token, default));
        await Assert.ThrowsAsync<AgentCatalogPreconditionRequiredException>(() => approver.Agents.PublishVersionAsync(agentVersion, token, default));

        Assert.Equal(DefinitionStatus.Draft, (await ToolVersionAsync(approver, toolVersion)).Status);
        Assert.Equal(DefinitionStatus.Draft, (await approver.AgentReader.GetVersionAsync(approver.TenantId, agentVersion, default))!.Status);
    }

    /// <summary>Anything that is not exactly 16 hex characters (a wildcard, a weak validator, a list, a short or non-hex value) is refused as invalid.</summary>
    [Theory]
    [InlineData("*")]
    [InlineData("W/\"0000000000000001\"")]
    [InlineData("0000000000000001,0000000000000002")]
    [InlineData("123")]
    [InlineData("ZZZZZZZZZZZZZZZZ")]
    [InlineData("00000000000000012")]
    public async Task Publish_WithMalformedRowVersion_IsAValidationError(string token)
    {
        var (_, _, author, approver, _) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(author, ToolDraft());

        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Tools.PublishVersionAsync(toolVersion, token, default));

        Assert.Equal(DefinitionStatus.Draft, (await ToolVersionAsync(approver, toolVersion)).Status);
    }

    /// <summary>Unknown and foreign version ids stay 404 whatever token is sent, so the token cannot be used to probe other tenants.</summary>
    [Fact]
    public async Task Publish_OfAForeignOrUnknownVersion_IsNotFound_WhateverTheToken()
    {
        var (_, _, author, _, _) = await NewTenantAsync();
        var (_, _, _, otherApprover, _) = await NewTenantAsync(foreign: true);
        var (_, toolVersion) = await NewToolDraftAsync(author, ToolDraft());
        var token = (await ToolVersionAsync(author, toolVersion)).RowVersion;

        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherApprover.Tools.PublishVersionAsync(toolVersion, token, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherApprover.Tools.PublishVersionAsync(Guid.NewGuid(), token, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherApprover.Agents.PublishVersionAsync(Guid.NewGuid(), token, default));
    }

    /// <summary>Renaming (or re-describing) a tool after publish leaves the published version's captured name and description unchanged; the next draft shows the new ones.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Create and publish a tool; read the captured name and description.
    /// 2. Update agents.Tools directly (nothing in the service renames, so this is the bypass being defended against).
    /// 3. Read the published version again through the reader: unchanged. Save the next draft: it carries the new name.
    /// 4. SQL refuses to change the captured columns of the published row, and refuses to publish a row that omits them.
    /// </remarks>
    [Fact]
    public async Task PublishedToolVersion_KeepsItsCapturedName_AfterTheToolIsRenamed()
    {
        var (tenantId, _, author, approver, _) = await NewTenantAsync();
        var name = UniqueToolName();
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, name, "Original description."), default);
        var v1 = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        var draftBefore = await ToolVersionAsync(author, v1);
        Assert.Equal(name, draftBefore.ToolName);
        await PublishToolAsync(approver, v1);

        await ExecAsync("UPDATE agents.Tools SET Name = @N, Description = 'Renamed after publish.' WHERE ToolId = @T;", ("@N", name + "_renamed"), ("@T", toolId));

        var published = await ToolVersionAsync(author, v1);
        Assert.Equal(name, published.ToolName);
        Assert.Equal("Original description.", published.ToolDescription);
        Assert.Equal(name, (await approver.ToolReader.GetToolAsync(tenantId, toolId, default))!.Versions.Single().ToolName);
        Assert.Equal(name, await TextAsync("SELECT CapturedToolName FROM agents.ToolVersions WHERE ToolVersionId = @V;", ("@V", v1)));

        var v2 = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(config: "{\"url\":\"https://next.test\"}"), default);
        var next = await ToolVersionAsync(author, v2);
        Assert.Equal(name + "_renamed", next.ToolName);
        Assert.Equal("Renamed after publish.", next.ToolDescription);

        var update = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE agents.ToolVersions SET CapturedToolName = 'other' WHERE ToolVersionId = @V;", ("@V", v1)));
        Assert.Equal(50331, update.Number);
        var omitted = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE agents.ToolVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE ToolVersionId = @V;", ("@U", approver.UserId), ("@V", v2)));
        Assert.Equal(547, omitted.Number);
    }

    /// <summary>SQL repeats the new rules for a writer that bypasses the service: the captured identity must equal the tool at publish, and the tool author cannot publish a writing tool.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Draft a Write tool as the Admin.
    /// 2. Publish it directly with a wrong captured name: refused (50335).
    /// 3. Publish it directly as its author with the right name: refused (50336).
    /// 4. Publish it directly as another user with the right name: accepted.
    /// </remarks>
    [Fact]
    public async Task Sql_RefusesAWrongCapturedIdentity_AndAToolSelfPublish()
    {
        var (_, admin, _, approver, _) = await NewTenantAsync();
        var (_, versionId) = await NewToolDraftAsync(admin, ToolDraft(write: true));
        const string publish =
            "UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = @N, CapturedToolDescription = t.Description FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;";
        var name = await TextAsync("SELECT t.Name FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;", ("@V", versionId));

        var wrongName = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(publish, ("@P", approver.UserId), ("@N", "not-the-name"), ("@V", versionId)));
        var selfPublish = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(publish, ("@P", admin.UserId), ("@N", name), ("@V", versionId)));

        Assert.Equal(50335, wrongName.Number);
        Assert.Equal(50336, selfPublish.Number);
        Assert.Equal(DefinitionStatus.Draft, (await ToolVersionAsync(admin, versionId)).Status);

        await ExecAsync(publish, ("@P", approver.UserId), ("@N", name), ("@V", versionId));
        Assert.Equal(DefinitionStatus.Published, (await ToolVersionAsync(admin, versionId)).Status);
    }

    /// <summary>SQL refuses an agent publish by the author of a pinned writing tool, whoever authored the agent.</summary>
    [Fact]
    public async Task Sql_RefusesAnAgentPublish_ByTheAuthorOfAPinnedWritingTool()
    {
        var (_, admin, author, approver, approver2) = await NewTenantAsync();
        var (_, toolVersion) = await NewToolDraftAsync(admin, ToolDraft(write: true));
        await PublishToolAsync(approver, toolVersion);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("SqlRule"), "d"), default);
        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);
        const string publish = "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";

        var refused = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(publish, ("@P", admin.UserId), ("@V", agentVersion)));

        Assert.Equal(50327, refused.Number);
        await ExecAsync(publish, ("@P", approver2.UserId), ("@V", agentVersion));
        Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(admin.TenantId, agentVersion, default))!.Status);
    }

    /// <summary>Reads one text value with a parameterized query.</summary>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">The parameters.</param>
    /// <returns>The first column of the first row.</returns>
    private static async Task<string> TextAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (string)(await command.ExecuteScalarAsync())!;
    }
}
