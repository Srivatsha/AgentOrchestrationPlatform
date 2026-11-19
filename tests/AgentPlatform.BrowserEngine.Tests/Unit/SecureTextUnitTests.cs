// File: SecureTextUnitTests.cs
// build-browser-engine part 2, pure tests (no browser, no database) for the secure text decisions and holders:
//   BE-C19/BE-C20  SecureTextGuardTests: the pure decision over page facts (host, scheme, frame origins, element kinds);
//   BE-C19         HostGateTests: the interim start-host source and the ONE seam the wizard's credential-host policy plugs into (exact match, no subdomain, fail closed);
//   BE-C22         SecretTextTests / BrowserSessionStateTests.SessionTypeHoldsNoStringOfSecretShape: the holder prints as a marker, cannot be serialised, clears; no session, registry,
//                  outcome or context type has a field that can hold a typed value;
//   BE-C27         DriverEnvironmentTests: the debug variables are stripped from the environment the driver inherits;
//   BE-C32         BrowserDefinitionRules and BrowserConnectionSettings agree on what a Browser connection's parameters may hold.

using System.Reflection;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Playwright;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Pure secure text tests.</summary>
public sealed class SecureTextUnitTests
{
    /// <summary>Builds page facts for the guard with sensible defaults (a password input on the allowed host).</summary>
    private static SecureTextPageFacts Facts(string url = "https://allowed.test/login", string origin = "https://allowed.test", string[]? frames = null, string? elementOrigin = null, string tag = "input", string type = "password", bool editable = false, bool disabled = false, bool hidden = false) =>
        new(url, frames ?? new[] { origin }, elementOrigin ?? origin, tag, type, editable, disabled, hidden);

    /// <summary>Runs the pure guard decision with a gate that allows one host.</summary>
    private static string? Decide(SecureTextPageFacts facts, string field = "password", bool plainHttp = false, string allowed = "allowed.test") =>
        SecureTextGuard.Decide(facts, field, host => host == allowed, plainHttp, out _);

    /// <summary>BE-C19, BE-C20: the pure decision over page facts.</summary>
    [Fact]
    public void GuardDecidesFromPageFacts()
    {
        Assert.Null(Decide(Facts()));
        Assert.Null(Decide(Facts(type: "text"), "username"));
        Assert.Null(Decide(Facts(type: "email"), "username"));
        Assert.Null(Decide(Facts(type: ""), "username"));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, Decide(Facts(url: "https://other.test/")));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, Decide(Facts(url: "http://allowed.test/", origin: "http://allowed.test")));   // plain http outside Development and Test
        Assert.Null(Decide(Facts(url: "http://allowed.test:7801/", origin: "http://allowed.test:7801"), plainHttp: true));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, Decide(Facts(url: "about:blank")));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, Decide(Facts(url: "https://127.0.0.1/")));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, Decide(Facts(url: "https://sub.allowed.test/")));                           // exact host only
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, Decide(Facts(frames: new[] { "https://frame.test", "https://allowed.test" })));
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, Decide(Facts(frames: new[] { "null", "https://allowed.test" })));
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, Decide(Facts(elementOrigin: "null")));
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, Decide(Facts(frames: Array.Empty<string>())));
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(type: "text")));                                            // a password into a text box
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(type: "password"), "username"));
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(tag: "textarea", type: "")));
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(editable: true)));
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(disabled: true)));
        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, Decide(Facts(hidden: true)));
    }

    /// <summary>BE-C19: the interim source allows exactly the start host; the seam fails closed on an empty host and never matches a subdomain or a suffix.</summary>
    [Fact]
    public void StartHostGateIsExactAndFailsClosed()
    {
        var gate = new ConnectionStartHostGate("allowed.test");
        var tenant = Guid.NewGuid();
        Assert.True(gate.IsAllowedAsync(tenant, Guid.NewGuid(), "scope", "allowed.test", default).Result);
        Assert.False(gate.IsAllowedAsync(tenant, Guid.NewGuid(), "scope", "sub.allowed.test", default).Result);
        Assert.False(gate.IsAllowedAsync(tenant, Guid.NewGuid(), "scope", "allowed.test.evil.test", default).Result);
        Assert.False(gate.IsAllowedAsync(tenant, Guid.NewGuid(), "scope", string.Empty, default).Result);
        Assert.False(new ConnectionStartHostGate(string.Empty).IsAllowedAsync(tenant, Guid.NewGuid(), "scope", string.Empty, default).Result);
        Assert.True(BrowserConnectionSettings.TryParse("https://Allowed.Test./start", "{}", out var settings));
        Assert.Equal("allowed.test", settings.StartHost); // IDN-normalised, lower case, no trailing dot
    }

    /// <summary>BE-C22: the secure text holder prints as a fixed marker, serialises to nothing, and clears.</summary>
    [Fact]
    public void SecretTextIsRedactedAndClears()
    {
        const string value = "Hunter2-NeverPrintThis";
        var secret = new SecretText(value);

        Assert.DoesNotContain(value, secret.ToString(), StringComparison.Ordinal);
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Serialize(secret)); // it cannot be serialised at all
        Assert.DoesNotContain(value, new SecureTypeCommand(SecureTarget(), secret, "password", Context(), 1000, LoadWait.None).ToString(), StringComparison.Ordinal);
        Assert.Equal(value, secret.Reveal());
        secret.Clear();
        Assert.True(secret.IsCleared);
        Assert.Equal(string.Empty, secret.Reveal());
    }

    /// <summary>A fixed CSS target for the holder tests.</summary>
    private static BrowserTarget SecureTarget() => new(Array.Empty<string>(), TargetKind.Css, "#pw", null);

    /// <summary>A context whose callbacks do nothing, for the holder tests.</summary>
    private static SecureTextContext Context() => new() { HostAllowedAsync = (_, _) => Task.FromResult(false), BeforeTypingAsync = (_, _) => Task.CompletedTask, RefusedAsync = (_, _, _) => Task.CompletedTask };

    /// <summary>BE-C22: no session, registry, outcome or context type has a field that can hold a typed value: the only strings are fixed labels, and the only secret holder is SecretText.</summary>
    [Fact]
    public void SessionTypeHoldsNoStringOfSecretShape()
    {
        var types = new[] { typeof(BrowserSessionEntry), typeof(BrowserSessionRegistry), typeof(BrowserToolOutcome), typeof(BrowserToolCall), typeof(SecureTextContext), typeof(SecureTextFacts), typeof(BrowserAuditContext), typeof(BrowserSessionOpened), typeof(BrowserSessionClosed) };
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "Handle", "NodeId", "ProfileDirectory", "LogLabel", "HandlePrefix", "Reason", "TargetHost", "FieldKind", "OperationKey", "ResultJson", "ErrorCode", "ErrorMessage", "ToolCredentialTargetType", "ToolCredentialScopeName", "FixedParametersJson", "ArgumentsJson", "Prefix" };
        foreach (var type in types)
        {
            var members = type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => f.FieldType == typeof(string) || f.FieldType == typeof(char[]) || f.FieldType == typeof(SecretText))
                .Select(f => f.Name.Trim('<', '>', '_').Split('>')[0]);
            Assert.All(members, name => Assert.True(allowed.Contains(name) || name.Contains("k__BackingField", StringComparison.Ordinal) || allowed.Contains(char.ToUpperInvariant(name[0]) + name[1..]), type.Name + "." + name));
        }

        var session = typeof(PlaywrightBrowserEngine).Assembly.GetType("AgentPlatform.BrowserEngine.Playwright.PlaywrightBrowserSession")!;
        var stringFields = session.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(string) || f.FieldType == typeof(char[]) || f.FieldType == typeof(SecretText)).Select(f => f.Name).ToArray();
        Assert.Empty(stringFields);
    }

    /// <summary>BE-C27: the driver's debug variables are removed from the environment the driver inherits; unrelated variables and a non-pw DEBUG stay.</summary>
    [Fact]
    public void DriverEnvironmentStripsDebugVariables()
    {
        var env = new Dictionary<string, string?> { ["DEBUG"] = "pw:api,pw:protocol", ["PWDEBUG"] = "1", ["PW_LOG"] = "x", ["DEBUG_FILE"] = "c:\\x.log", ["PATH"] = "keep" };

        var removed = PlaywrightDriverEnvironment.StripDebugVariables(n => env.GetValueOrDefault(n), (n, v) => env[n] = v);

        Assert.Equal(4, removed);
        Assert.All(new[] { "DEBUG", "PWDEBUG", "PW_LOG", "DEBUG_FILE" }, n => Assert.Null(env[n]));
        Assert.Equal("keep", env["PATH"]);
        var other = new Dictionary<string, string?> { ["DEBUG"] = "express:*" };
        Assert.Equal(0, PlaywrightDriverEnvironment.StripDebugVariables(n => other.GetValueOrDefault(n), (n, v) => other[n] = v));
        Assert.Equal("express:*", other["DEBUG"]);
    }

    /// <summary>BE-C32: the platform's parameter rules and the engine's parser agree on a corpus of parameter objects (what the platform accepts the engine parses; what it refuses the engine fails closed on).</summary>
    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"outboundHosts\":[\"cdn.example.test\",\".static.example.test\"],\"sessionMode\":\"perNode\",\"acceptDownloads\":true,\"screenshotOnFailure\":false,\"screenshotPerStep\":true,\"trace\":true}", true)]
    [InlineData("{\"sessionMode\":\"node\"}", true)]
    [InlineData("{\"outboundHosts\":[\"*.example.test\"]}", false)]
    [InlineData("{\"outboundHosts\":\"cdn.example.test\"}", false)]
    [InlineData("{\"outboundHosts\":[1]}", false)]
    [InlineData("{\"sessionMode\":\"forever\"}", false)]
    [InlineData("{\"trace\":\"yes\"}", false)]
    [InlineData("{\"screenshotPerStep\":1}", false)]
    public void PlatformRulesAndEngineParserAgree(string parameters, bool valid)
    {
        var platform = !BrowserDefinitionRules.ValidateParameters(parameters).Any();
        Assert.Equal(valid, platform);
        Assert.Equal(valid, BrowserConnectionSettings.TryParse("https://allowed.test/", parameters, out _));
    }

    /// <summary>BE-C01, the manifest of a Browser definition validates with no operations and refuses operations; HttpApi definitions still need at least one.</summary>
    [Fact]
    public void BrowserManifestValidatesWithNoOperations()
    {
        var engines = new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["Browser"] = new HashSet<string>(StringComparer.Ordinal) { "playwright" },
            ["HttpApi"] = new HashSet<string>(StringComparer.Ordinal) { "generic" },
        });
        var validator = new ConnectorManifestValidator();

        var ok = validator.Validate(BrowserDefinitionRules.Manifest("Portal browser"), engines);
        Assert.True(ok.IsValid, string.Join(",", ok.Errors.Select(e => e.Code + e.Path)));

        var withOperation = System.Text.Json.Nodes.JsonNode.Parse(BrowserDefinitionRules.Manifest("x"))!.AsObject();
        withOperation["operations"] = System.Text.Json.Nodes.JsonNode.Parse("[{\"key\":\"x\",\"displayName\":\"x\",\"category\":\"c\",\"description\":\"d\",\"http\":{\"method\":\"GET\",\"path\":\"/x\",\"recordsPath\":\"\"}}]");
        Assert.Contains(validator.Validate(withOperation.ToJsonString(), engines).Errors, e => e.Code == "OPERATIONS_NOT_ALLOWED");

        var http = System.Text.Json.Nodes.JsonNode.Parse(BrowserDefinitionRules.Manifest("x"))!.AsObject();
        http["engine"] = "HttpApi";
        http["provider"] = "generic";
        Assert.Contains(validator.Validate(http.ToJsonString(), engines).Errors, e => e.Code == "OPERATIONS_REQUIRED");
    }
}
