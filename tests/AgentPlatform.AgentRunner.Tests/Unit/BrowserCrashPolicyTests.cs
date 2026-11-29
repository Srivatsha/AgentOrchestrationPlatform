// File: BrowserCrashPolicyTests.cs
// Browser crash retry (owner 2026-11-26), no database: the submit classifier (every browser operation of the catalog), the RetryAfterBrowserCrash opt-in parsing, the decision
// (Transient retried, Validation never retried, opt-in, last attempt, the exact message text, no URL or secret in it) and the executor's mapping from recorded tool calls to the
// decision, using the REAL BrowserSubmitClassifier, BrowserCrashPolicy and AgentInvokeNodeExecutor.DecideBrowserCrash over real ToolVersionDefinition rows.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Unit;

/// <summary>The submit classifier, the opt-in and the crash decision.</summary>
public sealed class BrowserCrashPolicyTests
{
    private const string LostJson = "{\"error\":\"BROWSER_SESSION_LOST\",\"message\":\"The browser session is not available.\"}";

    private static readonly string[] AllBrowserOperations =
    {
        "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "handle_dialog", "upload_file", "wait_for_page_load",
        "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "scroll",
        "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
    };

    /// <summary>Each browser operation is classified exactly as documented; the submitting set is exactly the six named operations.</summary>
    [Fact]
    public void Classifier_NamesExactlyTheSixSubmittingOperations()
    {
        var expected = new[] { "click", "send_hotkey", "upload_file", "handle_dialog", "set_checked", "select_item" };
        Assert.Equal(expected.OrderBy(x => x), BrowserSubmitClassifier.SubmittingOperations.OrderBy(x => x));
        foreach (var operation in AllBrowserOperations)
        {
            Assert.Equal(expected.Contains(operation), BrowserSubmitClassifier.IsSubmitting(operation));
            Assert.Equal(expected.Contains(operation), BrowserSubmitClassifier.AttemptSubmits(new[] { "open_browser", operation }));
        }

        Assert.False(BrowserSubmitClassifier.IsSubmitting(null));
        Assert.False(BrowserSubmitClassifier.AttemptSubmits(Array.Empty<string?>()));
        Assert.False(BrowserSubmitClassifier.AttemptSubmits(new string?[] { null, "type_into", "set_text" }));
    }

    /// <summary>The opt-in is absent=false, true/false in any case, and a bad value fails with the key named.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("False", false)]
    public void OptIn_Parses(string? raw, bool expected)
    {
        var properties = new Dictionary<string, string>();
        if (raw is not null)
        {
            properties[BrowserCrashPolicy.RetryAfterBrowserCrashKey] = raw;
        }

        Assert.Equal(expected, BrowserCrashPolicy.ReadOptIn(properties));
    }

    /// <summary>A value that is not true or false is refused naming the key.</summary>
    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("maybe")]
    public void OptIn_BadValue_Throws(string raw)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => BrowserCrashPolicy.ReadOptIn(new Dictionary<string, string> { [BrowserCrashPolicy.RetryAfterBrowserCrashKey] = raw }));
        Assert.Equal("The node property RetryAfterBrowserCrash must be true or false.", ex.Message);
        Assert.DoesNotContain(raw, ex.Message);
    }

    /// <summary>A long bad value is never echoed: the message is the same fixed text.</summary>
    [Fact]
    public void OptIn_LongBadValue_IsNotEchoed()
    {
        var raw = new string('x', 100);
        var ex = Assert.Throws<InvalidOperationException>(() => BrowserCrashPolicy.ReadOptIn(new Dictionary<string, string> { [BrowserCrashPolicy.RetryAfterBrowserCrashKey] = raw }));
        Assert.Equal("The node property RetryAfterBrowserCrash must be true or false.", ex.Message);
        Assert.DoesNotContain("xxx", ex.Message);
    }

    /// <summary>
    /// Every operation of the BrowserAutomation connector catalog (the embedded manifest the Runner registers, 34 operations) is in exactly one of SubmittingOperations and
    /// NonSubmittingOperations, so a new operation can never default silently; and neither list names an operation the catalog does not have.
    /// </summary>
    /// <remarks>Steps: read the embedded BrowserAutomation.connector.json; collect the operation keys; compare with the union of the two lists, and check the lists do not overlap.</remarks>
    [Fact]
    public void Classifier_CoversEveryCatalogOperation_InExactlyOneList()
    {
        var assembly = typeof(AgentPlatform.AgentToolkit.Infrastructure.Manifests.EmbeddedConnectorDefinitionSource).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("BrowserAutomation.connector.json", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        var keys = System.Text.Json.JsonDocument.Parse(stream).RootElement.GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("key").GetString()!).ToList();

        Assert.Equal(34, keys.Count);
        var missing = keys.Where(k => !BrowserSubmitClassifier.SubmittingOperations.Contains(k) && !BrowserSubmitClassifier.NonSubmittingOperations.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "Classify these browser operations as submitting or non-submitting: " + string.Join(", ", missing));
        Assert.Empty(BrowserSubmitClassifier.SubmittingOperations.Intersect(BrowserSubmitClassifier.NonSubmittingOperations));
        Assert.Empty(BrowserSubmitClassifier.SubmittingOperations.Concat(BrowserSubmitClassifier.NonSubmittingOperations).Except(keys));
    }

    /// <summary>The decision table: no submit retries, opt-in retries, the last attempt says no attempts left.</summary>
    [Theory]
    [InlineData(1, 3, false, false, NodeErrorCategory.Transient, "Browser crashed, retrying (attempt 2 of 3).")]
    [InlineData(2, 3, false, false, NodeErrorCategory.Transient, "Browser crashed, retrying (attempt 3 of 3).")]
    [InlineData(1, 3, true, true, NodeErrorCategory.Transient, "Browser crashed, retrying (attempt 2 of 3).")]
    [InlineData(3, 3, false, false, NodeErrorCategory.Transient, "Browser crashed. No attempts left (3 of 3).")]
    [InlineData(3, 3, true, true, NodeErrorCategory.Transient, "Browser crashed. No attempts left (3 of 3). The step had already acted, so it may have submitted something already.")]
    [InlineData(3, 3, true, false, NodeErrorCategory.Transient, "Browser crashed. No attempts left (3 of 3). The step had already acted, so it may have submitted something already.")]
    [InlineData(1, 1, true, false, NodeErrorCategory.Transient, "Browser crashed. No attempts left (1 of 1). The step had already acted, so it may have submitted something already.")]
    [InlineData(1, 1, false, false, NodeErrorCategory.Transient, "Browser crashed. No attempts left (1 of 1).")]
    [InlineData(0, 0, false, false, NodeErrorCategory.Transient, "Browser crashed. No attempts left (1 of 1).")]
    public void Decide_Table(int attempt, int max, bool submitted, bool optedIn, NodeErrorCategory category, string message)
    {
        var decision = BrowserCrashPolicy.Decide(attempt, max, submitted, optedIn);

        Assert.Equal(category, decision.Category);
        Assert.Equal(message, decision.Message);
    }

    /// <summary>A step that already submitted and was not opted in is Validation (never retried) with a plain message that says how to allow a retry.</summary>
    [Fact]
    public void Decide_SubmittedWithoutOptIn_IsValidation_AndSaysHowToAllow()
    {
        var decision = BrowserCrashPolicy.Decide(1, 3, submitted: true, optedIn: false);

        Assert.Equal(NodeErrorCategory.Validation, decision.Category);
        Assert.Contains("crashed", decision.Message, StringComparison.Ordinal);
        Assert.Contains("already acted", decision.Message, StringComparison.Ordinal);
        Assert.Contains("not retried", decision.Message, StringComparison.Ordinal);
        Assert.Contains("may have submitted", decision.Message, StringComparison.Ordinal);
        Assert.Contains("Retry after browser crash", decision.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("http", decision.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ToolVersionDefinition Tool(string name, string connector, string? operationKey) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, name, "d", 1, DefinitionStatus.Published, connector, "{}", "{}", ToolSideEffect.ReadOnly,
        null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "0000000000000000", ConnectorOperationKey: operationKey);

    private static HarnessResult Crashed(params HarnessToolCallRecord[] records) =>
        new(HarnessOutcome.ToolPlatformFault, null, new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 1, records, LostJson);

    private static HarnessToolCallRecord Call(string tool, bool refused = false) => new(1, "c", tool, "{}", false, refused, LostJson);

    private static NodeContext Context(int attempt, int max) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "agent1", "agent.invoke", new Dictionary<string, string>(), 1, null, null, attempt, max);

    private static readonly PinnedTool[] Tools =
    {
        new(Tool("open_the_portal", "BrowserAutomation", "open_browser")),
        new(Tool("read_total", "BrowserAutomation", "get_text")),
        new(Tool("type_user", "BrowserAutomation", "type_into")),
        new(Tool("press_pay", "BrowserAutomation", "click")),
        new(Tool("click", "HttpApi", "request")), // a non-browser tool that happens to share a browser operation's name never counts
    };

    /// <summary>A crash after only reading and typing is retried (Transient) with the exact next-attempt text.</summary>
    [Fact]
    public void Executor_CrashAfterReadingAndTyping_IsTransient()
    {
        var result = Crashed(Call("open_the_portal"), Call("type_user"), Call("read_total"));

        var decision = AgentInvokeNodeExecutor.DecideBrowserCrash(Context(1, 3), result, Tools, optedIn: false);

        Assert.Equal(NodeErrorCategory.Transient, decision.Category);
        Assert.Equal("Browser crashed, retrying (attempt 2 of 3).", decision.Message);
    }

    /// <summary>A crash after a click is Validation unless the author opted in; with the opt-in it is Transient; the last attempt says no attempts left.</summary>
    [Fact]
    public void Executor_CrashAfterClick_ValidationUnlessOptedIn()
    {
        var result = Crashed(Call("open_the_portal"), Call("press_pay"));

        Assert.Equal(NodeErrorCategory.Validation, AgentInvokeNodeExecutor.DecideBrowserCrash(Context(1, 3), result, Tools, optedIn: false).Category);
        var optedIn = AgentInvokeNodeExecutor.DecideBrowserCrash(Context(1, 3), result, Tools, optedIn: true);
        Assert.Equal(NodeErrorCategory.Transient, optedIn.Category);
        Assert.Equal("Browser crashed, retrying (attempt 2 of 3).", optedIn.Message);
        const string lastAfterSubmit = "Browser crashed. No attempts left (3 of 3). The step had already acted, so it may have submitted something already.";
        Assert.Equal(lastAfterSubmit, AgentInvokeNodeExecutor.DecideBrowserCrash(Context(3, 3), result, Tools, optedIn: true).Message);
        Assert.Equal(lastAfterSubmit, AgentInvokeNodeExecutor.DecideBrowserCrash(Context(3, 3), result, Tools, optedIn: false).Message);
        var readOnly = Crashed(Call("open_the_portal"), Call("read_total"));
        Assert.Equal("Browser crashed. No attempts left (3 of 3).", AgentInvokeNodeExecutor.DecideBrowserCrash(Context(3, 3), readOnly, Tools, optedIn: false).Message);
    }

    /// <summary>A refused click did nothing, a tool name no pinned browser tool owns is ignored, and a non-browser tool never counts.</summary>
    [Fact]
    public void Executor_RefusedAndUnknownAndNonBrowserCalls_DoNotCount()
    {
        var result = Crashed(Call("press_pay", refused: true), Call("made_up_tool"), Call("click"));

        var decision = AgentInvokeNodeExecutor.DecideBrowserCrash(Context(1, 2), result, Tools, optedIn: false);

        Assert.Equal(NodeErrorCategory.Transient, decision.Category);
        Assert.Equal("Browser crashed, retrying (attempt 2 of 2).", decision.Message);
    }

    /// <summary>The text carries only fixed words and two numbers, never a call's arguments, result or a URL.</summary>
    [Fact]
    public void Executor_Message_HoldsNoCallContent()
    {
        var secretCall = new HarnessToolCallRecord(1, "c", "press_pay", "{\"selector\":\"#secret-token\",\"url\":\"https://bank.example/pay\"}", false, false, "{\"error\":\"BROWSER_SESSION_LOST\",\"message\":\"page said hunter2\"}");

        foreach (var optedIn in new[] { false, true })
        {
            var decision = AgentInvokeNodeExecutor.DecideBrowserCrash(Context(1, 3), Crashed(secretCall), Tools, optedIn);
            Assert.DoesNotContain("secret-token", decision.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("bank.example", decision.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", decision.Message, StringComparison.Ordinal);
        }
    }
}
