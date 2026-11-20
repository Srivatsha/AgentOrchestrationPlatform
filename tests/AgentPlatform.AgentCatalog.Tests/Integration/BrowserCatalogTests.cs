// File: BrowserCatalogTests.cs
// build-browser-engine, BE-C50: against the REAL catalog readers and writers over the migrated test database, the ten browser operations that stay Planned (inject_javascript,
// set_browser_data, get_browser_data, block_user_input, drag_and_drop, ocr_text, window_operation, set_focus, find_elements, for_each_element) are refused at tool save and at tool
// publish, whatever else the catalog says. The catalog's state depends on whether a Runner with the Browser engine has registered the 24 other operations in this database, so the
// refusal code is either OPERATION_NOT_AVAILABLE (the connector has Available operations) or CONNECTOR_NOT_AVAILABLE (it has none yet); both are refusals, and nothing is stored.
// The publish case reaches a Planned row the way no caller could (plain SQL on a draft), as the sibling tests do, to prove the publish gate itself.

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Planned browser operations stay refused at save and publish.</summary>
public sealed class BrowserCatalogTests
{
    private static readonly string[] Planned =
    {
        "inject_javascript", "set_browser_data", "get_browser_data", "block_user_input", "drag_and_drop", "ocr_text", "window_operation", "set_focus", "find_elements", "for_each_element",
    };

    private static string[] RefusalCodes => new[] { ConnectorOperationRule.NotAvailableCode, ConnectorOperationRule.ConnectorNotAvailableCode };

    /// <summary>Creates a tenant with an author and an approver (maker and checker) for one test.</summary>
    private static async Task<(Actor Author, Actor Approver)> WorldAsync()
    {
        var tenant = await CreateTenantAsync();
        return (ActAs(tenant, await CreateUserAsync(), AuthorCodes), ActAs(tenant, await CreateUserAsync(), ApproverCodes));
    }

    /// <summary>Saving a tool on any Planned browser operation is refused with an availability code and stores nothing.</summary>
    [Fact]
    public async Task PlannedOperationsStillRefused()
    {
        var (author, _) = await WorldAsync();
        var toolId = await author.Tools.CreateToolAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateToolRequest(null, "browser_" + Guid.NewGuid().ToString("N")[..10], "planned browser operations"), default);
        foreach (var key in Planned)
        {
            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
                author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: "BrowserAutomation") with { ConnectorOperationKey = key }, default));
            Assert.Contains(error.Code, RefusalCodes);
        }

        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));
    }

    /// <summary>A draft pointed at a Planned browser operation by plain SQL is refused at publish with an availability code and stays a draft.</summary>
    [Fact]
    public async Task PlannedOperationsAreRefusedAtPublish()
    {
        var (author, approver) = await WorldAsync();
        foreach (var key in new[] { "inject_javascript", "set_browser_data", "get_browser_data" })
        {
            var toolId = await author.Tools.CreateToolAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateToolRequest(null, "browser_" + Guid.NewGuid().ToString("N")[..10], "planned browser operations"), default);
            var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
            await ExecAsync("UPDATE agents.ToolVersions SET ConnectorType = 'BrowserAutomation', ConnectorOperationKey = @K WHERE ToolVersionId = @V;", ("@K", key), ("@V", versionId));
            var reviewed = (await approver.ToolReader.GetVersionsAsync(approver.TenantId, new[] { versionId }, default)).Single();
            Assert.Equal("Planned", reviewed.OperationStatus);

            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Tools.PublishVersionAsync(versionId, reviewed.RowVersion, default));
            Assert.Contains(error.Code, RefusalCodes);
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND Status = 'Draft';", ("@V", versionId)));
        }
    }
}
