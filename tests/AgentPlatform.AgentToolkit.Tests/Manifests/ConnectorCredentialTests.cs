// File: ConnectorCredentialTests.cs
// Tests of connector credential placement and redaction (build-connector-credentials part 2), all pure (no database, no network):
//   * the manifest validator recognises auth placement database-login (type databaseLogin) and refuses its inconsistent forms, and keeps the old placements;
//   * ConnectorCredential builds the header, query, Basic and Bearer placements from the lease's named fields, refuses database-login and oauth2 for the HTTP
//     engine with PLACEMENT_NOT_SUPPORTED, and reports a missing field generically;
//   * its text and JSON forms never show a value, and SecretScrubber removes the exact values (raw, JSON-escaped, URL-escaped, Basic base64) of length six or more;
//   * N1: a fixed parameter on the very name the credential occupies is refused, case-insensitively.

using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Manifests;

/// <summary>Credential placement, redaction and N1 tests.</summary>
public sealed class ConnectorCredentialTests
{
    private const string Key = "sk-live-0123456789abcdef";

    private static readonly ConnectorManifestValidator Validator = new();

    private static ManifestValidationResult Check(JsonObject manifest) => Validator.Validate(manifest.ToJsonString(), RegisteredEngines.HttpApiOnly);

    private static JsonObject WithAuth(string authJson)
    {
        var manifest = ConnectorManifestValidatorTests.Valid();
        manifest["auth"] = JsonNode.Parse(authJson);
        return manifest;
    }

    private static ManifestAuth AuthOf(string authJson)
    {
        var result = Check(WithAuth(authJson));
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Path)));
        return result.Manifest!.Auth;
    }

    private static IReadOnlyDictionary<string, string> Fields(params (string Name, string Value)[] pairs) => pairs.ToDictionary(p => p.Name, p => p.Value);

    /// <summary>database-login is a recognised, validated placement: with the type, with or without the placement block.</summary>
    [Fact]
    public void DatabaseLogin_IsRecognisedAndValidated()
    {
        var withBlock = AuthOf("""{ "type": "databaseLogin", "placement": { "in": "database-login" } }""");
        Assert.Equal(("databaseLogin", "database-login", null), (withBlock.Type, withBlock.PlacementIn, withBlock.PlacementName));

        var implied = AuthOf("""{ "type": "databaseLogin" }""");
        Assert.Equal("database-login", implied.PlacementIn);
    }

    /// <summary>The inconsistent forms are refused: a name on a database-login placement, the placement under another type, the type with a header placement.</summary>
    [Theory]
    [InlineData("""{ "type": "databaseLogin", "placement": { "in": "database-login", "name": "X-Db" } }""")]
    [InlineData("""{ "type": "apiKey", "placement": { "in": "database-login" } }""")]
    [InlineData("""{ "type": "databaseLogin", "placement": { "in": "header", "name": "X-Api-Key" } }""")]
    [InlineData("""{ "type": "basic", "placement": { "in": "database-login" } }""")]
    public void DatabaseLogin_InconsistentForms_AreRefused(string authJson)
    {
        var result = Check(WithAuth(authJson));
        Assert.Contains(result.Errors, e => e.Code == "AUTH_PLACEMENT_INVALID");
    }

    /// <summary>The existing header and query placements still validate, and a missing name still fails.</summary>
    [Fact]
    public void HeaderAndQueryPlacements_StillValidate()
    {
        var header = AuthOf("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }""");
        Assert.Equal(("header", "X-Api-Key"), (header.PlacementIn, header.PlacementName));
        Assert.Equal("query", AuthOf("""{ "type": "apiKey", "placement": { "in": "query", "name": "key" } }""").PlacementIn);
        Assert.Contains(Check(WithAuth("""{ "type": "apiKey", "placement": { "in": "header" } }""")).Errors, e => e.Path.StartsWith("$.auth.placement", StringComparison.Ordinal));
    }

    /// <summary>The apiKey header placement sets the named header from the apiKey field (or a plain secret's value field), replacing a same-named static header.</summary>
    [Fact]
    public void ApiKeyHeader_SetsTheHeader_AndWinsOverAStaticOne()
    {
        var auth = AuthOf("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }""");
        foreach (var field in new[] { "apiKey", "value" })
        {
            var created = ConnectorCredential.Create(auth, Fields((field, Key)));
            Assert.True(created.IsOk);
            using var message = new HttpRequestMessage(HttpMethod.Get, "https://upstream.example/v1/items");
            message.Headers.TryAddWithoutValidation("x-api-key", "static-value");
            created.Credential.ApplyHeaders(message);
            Assert.Equal(Key, Assert.Single(message.Headers.GetValues("X-Api-Key")));
        }
    }

    /// <summary>The query placement adds the parameter encoded and drops a same-named parameter (a model argument can never supply the key).</summary>
    [Fact]
    public void ApiKeyQuery_AddsTheParameter_AndDropsASameNamedOne()
    {
        var auth = AuthOf("""{ "type": "apiKey", "placement": { "in": "query", "name": "key" } }""");
        var credential = ConnectorCredential.Create(auth, Fields(("apiKey", "a b&c=d/6chars"))).Credential!;
        var sent = credential.ApplyToUri(new Uri("https://upstream.example/v1/items?q=1&KEY=attacker"));
        Assert.Equal("?q=1&key=a%20b%26c%3Dd%2F6chars", sent.Query);
        Assert.DoesNotContain("attacker", sent.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Basic and Bearer set the Authorization header; Basic needs both fields and a username without a colon.</summary>
    [Fact]
    public void BasicAndBearer_SetAuthorization()
    {
        var basic = ConnectorCredential.Create(AuthOf("""{ "type": "basic" }"""), Fields(("username", "svc-reader"), ("password", "p4ssw0rd-long"))).Credential!;
        using var one = new HttpRequestMessage(HttpMethod.Get, "https://upstream.example/");
        basic.ApplyHeaders(one);
        Assert.Equal("Basic", one.Headers.Authorization!.Scheme);
        Assert.Equal("svc-reader:p4ssw0rd-long", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(one.Headers.Authorization.Parameter!)));

        var bearer = ConnectorCredential.Create(AuthOf("""{ "type": "bearer" }"""), Fields(("token", Key))).Credential!;
        using var two = new HttpRequestMessage(HttpMethod.Get, "https://upstream.example/");
        bearer.ApplyHeaders(two);
        Assert.Equal(("Bearer", Key), (two.Headers.Authorization!.Scheme, two.Headers.Authorization.Parameter));

        Assert.Equal(ConnectorCredentialResult.SecretFieldMissing, ConnectorCredential.Create(AuthOf("""{ "type": "basic" }"""), Fields(("username", "a:b"), ("password", "x"))).FailureCode);
        Assert.Equal(ConnectorCredentialResult.SecretFieldMissing, ConnectorCredential.Create(AuthOf("""{ "type": "basic" }"""), Fields(("username", "only"))).FailureCode);
    }

    /// <summary>The HTTP engine refuses database-login and oauth2 with PLACEMENT_NOT_SUPPORTED, delivers nothing for none, and reports a missing field generically.</summary>
    [Fact]
    public void UnsupportedPlacements_AreRefused_AndNoneDeliversNothing()
    {
        var database = AuthOf("""{ "type": "databaseLogin" }""");
        Assert.False(ConnectorCredential.IsSupported(database));
        var refused = ConnectorCredential.Create(database, Fields(("username", "dbuser"), ("password", "dbpassword-1")));
        Assert.Equal((ConnectorCredentialResult.PlacementNotSupported, null), (refused.FailureCode, refused.Credential));

        var oauth = AuthOf("""{ "type": "oauth2ClientCredentials" }""");
        Assert.False(ConnectorCredential.IsSupported(oauth));
        Assert.Equal(ConnectorCredentialResult.PlacementNotSupported, ConnectorCredential.Create(oauth, Fields(("value", Key))).FailureCode);

        var none = ConnectorCredential.Create(AuthOf("""{ "type": "none" }"""), Fields());
        Assert.True(none.IsOk);
        Assert.Null(none.Credential);

        Assert.Equal(ConnectorCredentialResult.SecretFieldMissing, ConnectorCredential.Create(AuthOf("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }"""), Fields(("other", Key))).FailureCode);
    }

    /// <summary>A credential and a request that holds one print and serialize as redacted markers: no value, no field name.</summary>
    [Fact]
    public void Credential_IsRedactedInTextAndJson()
    {
        var credential = ConnectorCredential.Create(AuthOf("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }"""), Fields(("apiKey", Key))).Credential!;
        var operation = new ManifestOperation("list", "List", "Items", "Lists.", "GET", "/items", string.Empty, Array.Empty<ManifestParameter>(), null, null, null, null);
        var request = new HttpEngineRequest("https://upstream.example/v1", operation, new Dictionary<string, string>(), "https://upstream.example/v1/items", 10, 5, 1024, null, "tenant", credential);

        Assert.DoesNotContain(Key, credential.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Key, request.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(credential), StringComparison.Ordinal);
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(request), StringComparison.Ordinal);
        Assert.DoesNotContain(Key, $"{credential} {request}", StringComparison.Ordinal);
    }

    /// <summary>The scrubber removes the raw value, its JSON-escaped and URL-escaped forms and the Basic header's base64, and leaves short values alone.</summary>
    [Fact]
    public void Scrubber_RemovesEveryFormOfTheValue()
    {
        var credential = ConnectorCredential.Create(AuthOf("""{ "type": "basic" }"""), Fields(("username", "svc-reader"), ("password", "pa\"ss/word 1"))).Credential!;
        var values = credential.ScrubValues();
        var echoed = "user svc-reader pass pa\\\"ss/word 1 url pa%22ss%2Fword%201 header " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("svc-reader:pa\"ss/word 1"));
        var scrubbed = SecretScrubber.Scrub(echoed, values)!;
        Assert.DoesNotContain("svc-reader", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("ss/word", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("ss%2Fword", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("svc-reader:pa\"ss/word 1")), scrubbed, StringComparison.Ordinal);

        var shortValue = ConnectorCredential.Create(AuthOf("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }"""), Fields(("apiKey", "abc"))).Credential!;
        Assert.Empty(shortValue.ScrubValues());
    }

    /// <summary>A record that echoes the key is rewritten with the value removed and stays valid JSON.</summary>
    [Fact]
    public void ScrubRecord_RemovesTheValueFromJson()
    {
        using var document = JsonDocument.Parse("{\"id\":1,\"echo\":\"" + Key + "\",\"nested\":{\"h\":\"Key=" + Key + "\"}}");
        var scrubbed = SecretScrubber.ScrubRecord(document.RootElement, new[] { Key });
        var text = scrubbed.GetRawText();
        Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        Assert.Equal(1, scrubbed.GetProperty("id").GetInt32());
        Assert.Equal("[redacted]", scrubbed.GetProperty("echo").GetString());

        using var clean = JsonDocument.Parse("{\"id\":2}");
        Assert.Equal("{\"id\":2}", SecretScrubber.ScrubRecord(clean.RootElement, new[] { Key }).GetRawText());
    }

    private static ManifestOperation OperationWith(params string[] queryNames) =>
        new("list", "List", "Items", "Lists.", "GET", "/items", string.Empty, queryNames.Select(n => new ManifestParameter(n, "query", "string", false, null, null, null, null)).ToList(), null, null, null, null);

    /// <summary>N1: a fixed parameter on the name the credential occupies is refused for every placement, ignoring case, with one generic text; other names still pass.</summary>
    [Theory]
    [InlineData("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }""", "x-api-key")]
    [InlineData("""{ "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" } }""", "X-API-KEY")]
    [InlineData("""{ "type": "apiKey", "placement": { "in": "query", "name": "key" } }""", "Key")]
    [InlineData("""{ "type": "basic" }""", "authorization")]
    [InlineData("""{ "type": "bearer" }""", "Authorization")]
    public void FixedParameter_OnTheCredentialsName_IsRefused(string authJson, string fixedName)
    {
        var auth = AuthOf(authJson);
        var operation = OperationWith("q", fixedName);
        var problem = DefinitionRequestBuilder.ValidateFixedParameters(operation, JsonSerializer.Serialize(new Dictionary<string, string> { [fixedName] = "anything-here" }), out _, auth);
        Assert.NotNull(problem);
        Assert.Contains("credential", problem!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("anything-here", problem, StringComparison.Ordinal);

        Assert.Null(DefinitionRequestBuilder.ValidateFixedParameters(operation, "{\"q\":\"ok\"}", out var names, auth));
        Assert.Contains("q", names);

        // Without an auth block (older callers) the check is skipped and the declared name is accepted as before.
        Assert.Null(DefinitionRequestBuilder.ValidateFixedParameters(operation, JsonSerializer.Serialize(new Dictionary<string, string> { [fixedName] = "v" }), out _));
    }
}
