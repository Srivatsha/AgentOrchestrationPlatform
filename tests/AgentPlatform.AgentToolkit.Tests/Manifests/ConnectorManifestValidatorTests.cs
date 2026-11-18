// File: ConnectorManifestValidatorTests.cs
// Tests of the shared connector manifest validator (build-connector-framework, controls C7 to C13, C16, C22, C30). The validator is a pure
// class, so these run without a database; the same rules are exercised again through the real services in AgentCatalog.Tests (save,
// import, publish), where "no row is written" is asserted against SQL. Error assertions check codes and masked paths and that no submitted
// secret text appears anywhere in the errors.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Manifests;

/// <summary>Validator rules C7 to C13, C16 and C22.</summary>
public sealed class ConnectorManifestValidatorTests
{
    private static readonly ConnectorManifestValidator Validator = new();

    /// <summary>A valid manifest as a mutable tree.</summary>
    internal static JsonObject Valid() => JsonNode.Parse("""
    {
      "manifestVersion": 1, "engine": "HttpApi", "provider": "generic", "version": "1.0.0",
      "display": { "name": "Users", "description": "Reads users.", "iconKey": "http" },
      "auth": { "type": "apiKey", "placement": { "in": "header", "name": "X-Api-Key" }, "credentialScopeHint": "users-read" },
      "connectionParameters": { "type": "object", "properties": { "region": { "type": "string", "maxLength": 10 } }, "additionalProperties": false },
      "headers": { "Accept": "application/json" },
      "rateLimits": { "requestsPerMinute": 60 },
      "timeoutSeconds": 20,
      "operations": [
        { "key": "get_user", "displayName": "Get user", "category": "Users", "description": "One user.",
          "http": { "method": "GET", "path": "/users/{id}", "recordsPath": "" },
          "parameters": [ { "name": "id", "in": "path", "type": "string", "required": true, "maxLength": 40 },
                          { "name": "verbose", "in": "query", "type": "boolean" } ],
          "limit": 100 }
      ]
    }
    """)!.AsObject();

    private static ManifestValidationResult Check(JsonNode manifest, RegisteredEngines? engines = null) =>
        Validator.Validate(manifest.ToJsonString(), engines ?? RegisteredEngines.HttpApiOnly);

    private static JsonObject FirstOperation(JsonObject manifest) => manifest["operations"]![0]!.AsObject();

    /// <summary>A well-formed manifest passes and is parsed.</summary>
    [Fact]
    public void ValidManifest_Passes()
    {
        var result = Check(Valid());
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Path)));
        Assert.Equal("get_user", Assert.Single(result.Manifest!.Operations).Key);
    }

    /// <summary>C7: an engine nobody registered is refused with ENGINE_NOT_AVAILABLE.</summary>
    [Fact]
    public void RefusesUnknownEngine()
    {
        var manifest = Valid();
        manifest["engine"] = "Mongo";
        var result = Check(manifest);
        Assert.Contains(result.Errors, e => e.Code == "ENGINE_NOT_AVAILABLE" && e.Path == "$.engine");
    }

    /// <summary>C7: a provider not registered for the engine is refused with PROVIDER_NOT_AVAILABLE.</summary>
    [Fact]
    public void RefusesUnknownProvider()
    {
        var manifest = Valid();
        manifest["provider"] = "snowflake";
        Assert.Contains(Check(manifest).Errors, e => e.Code == "PROVIDER_NOT_AVAILABLE");
    }

    /// <summary>C8: only GET and HEAD, exactly: write verbs, other verbs, lower case and a padded GET are refused.</summary>
    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    [InlineData("TRACE")]
    [InlineData("CONNECT")]
    [InlineData("post")]
    [InlineData("get")]
    [InlineData("GET ")]
    public void RefusesNonReadMethods(string method)
    {
        var manifest = Valid();
        FirstOperation(manifest)["http"]!["method"] = method;
        Assert.Contains(Check(manifest).Errors, e => e.Code == "METHOD_NOT_ALLOWED");
    }

    /// <summary>C8: HEAD is allowed; the side effect is derived, so any value but Read is refused.</summary>
    [Fact]
    public void RefusesWriteSideEffect_AndAllowsHead()
    {
        var manifest = Valid();
        FirstOperation(manifest)["http"]!["method"] = "HEAD";
        Assert.True(Check(manifest).IsValid);
        FirstOperation(manifest)["sideEffect"] = "Write";
        Assert.Contains(Check(manifest).Errors, e => e.Code == "WRITE_NOT_SUPPORTED");
    }

    /// <summary>C9: a literal secret in a header value, a connection parameter default, a description, an operation text or the auth block is refused; no secret text is echoed.</summary>
    [Theory]
    [InlineData("header")]
    [InlineData("parameterDefault")]
    [InlineData("jwtDescription")]
    [InlineData("awsKeyInOperation")]
    [InlineData("authValue")]
    public void RefusesLiteralSecret(string where)
    {
        const string Jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJlMTIz";
        const string Aws = "AKIAIOSFODNN7EXAMPLE";
        var manifest = Valid();
        string secret;
        switch (where)
        {
            case "header":
                secret = "Bearer abc123def456";
                manifest["headers"] = new JsonObject { ["X-Custom"] = secret };
                break;
            case "parameterDefault":
                secret = "hunter2-very-secret";
                manifest["connectionParameters"]!["properties"]!["password"] = new JsonObject { ["type"] = "string", ["default"] = secret };
                break;
            case "jwtDescription":
                secret = Jwt;
                manifest["display"]!["description"] = "Use " + Jwt + " to call it.";
                break;
            case "awsKeyInOperation":
                secret = Aws;
                FirstOperation(manifest)["description"] = "Key " + Aws;
                break;
            default:
                secret = "sk-live-0123456789";
                manifest["auth"]!["value"] = secret;
                break;
        }

        var result = Check(manifest);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code is "LITERAL_SECRET" or "AUTH_KEY_NOT_ALLOWED" or "SECRET_PARAMETER");
        var text = string.Join(" ", result.Errors.Select(e => e.Code + e.Path + e.Message));
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
    }

    /// <summary>C10: a path template is a path: URLs, //host, dot segments, backslash, @, query, fragment, percent, partial and undeclared placeholders are refused.</summary>
    [Theory]
    [InlineData("https://evil.example/x")]
    [InlineData("//evil.example/x")]
    [InlineData("/a/../b")]
    [InlineData("/a/./b")]
    [InlineData("/a//b")]
    [InlineData("/a\\b")]
    [InlineData("/@evil")]
    [InlineData("/x?y=1")]
    [InlineData("/x#f")]
    [InlineData("/%2e%2e/x")]
    [InlineData("/a/{id}x")]
    [InlineData("/{undeclared}")]
    [InlineData("/a b")]
    [InlineData("users")]
    public void RefusesUnsafePathTemplates(string path)
    {
        var manifest = Valid();
        FirstOperation(manifest)["http"]!["path"] = path;
        var result = Check(manifest);
        Assert.Contains(result.Errors, e => e.Code is "PATH_TEMPLATE_INVALID" or "PATH_PLACEHOLDER_UNDECLARED");
    }

    /// <summary>C11: the platform-reserved header names are refused in any case.</summary>
    [Theory]
    [InlineData("Host")]
    [InlineData("authorization")]
    [InlineData("Proxy-Authorization")]
    [InlineData("COOKIE")]
    [InlineData("Set-Cookie")]
    [InlineData("Content-Length")]
    [InlineData("Transfer-Encoding")]
    [InlineData("Connection")]
    [InlineData("Upgrade")]
    [InlineData("TE")]
    [InlineData("Forwarded")]
    [InlineData("X-Forwarded-For")]
    [InlineData("x-forwarded-host")]
    [InlineData("X-Real-IP")]
    [InlineData("traceparent")]
    [InlineData("TraceState")]
    [InlineData("baggage")]
    public void RefusesForbiddenHeaders(string name)
    {
        var manifest = Valid();
        manifest["headers"] = new JsonObject { [name] = "x" };
        Assert.Contains(Check(manifest).Errors, e => e.Code is "HEADER_FORBIDDEN" or "HEADER_NAME_INVALID" or "LITERAL_SECRET");
    }

    /// <summary>C11, C30: a parameter cannot be placed in a header or the body, or carry a CR/LF header value.</summary>
    [Theory]
    [InlineData("header")]
    [InlineData("body")]
    [InlineData("cookie")]
    public void RefusesHeaderParameterLocation(string location)
    {
        var manifest = Valid();
        FirstOperation(manifest)["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "x", ["in"] = location, ["type"] = "string" });
        Assert.Contains(Check(manifest).Errors, e => e.Code == "PARAMETER_LOCATION_NOT_ALLOWED");
        var withLineBreak = Valid();
        withLineBreak["headers"] = new JsonObject { ["X-Ok"] = "a\r\nHost: evil" };
        Assert.Contains(Check(withLineBreak).Errors, e => e.Code == "HEADER_VALUE_INVALID");
    }

    /// <summary>C12: remote and non-fragment references, $id and a foreign $schema are refused in every schema.</summary>
    [Theory]
    [InlineData("$ref", "https://evil.example/schema.json")]
    [InlineData("$ref", "file:///etc/passwd")]
    [InlineData("$ref", "other.json#/x")]
    [InlineData("$id", "https://evil.example/id")]
    [InlineData("$schema", "https://evil.example/meta")]
    public void RefusesRemoteRefs(string keyword, string value)
    {
        var manifest = Valid();
        manifest["connectionParameters"]!["properties"]!["region"]![keyword] = value;
        Assert.Contains(Check(manifest).Errors, e => e.Code == "SCHEMA_REMOTE_REF");
        var output = Valid();
        FirstOperation(output)["outputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["a"] = new JsonObject { [keyword] = value } } };
        Assert.Contains(Check(output).Errors, e => e.Code == "SCHEMA_REMOTE_REF");
    }

    /// <summary>C12: a same-document fragment reference and the 2020-12 meta-schema id are allowed.</summary>
    [Fact]
    public void AllowsLocalRefsAndTheMetaSchemaId()
    {
        var manifest = Valid();
        manifest["connectionParameters"]!["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        manifest["connectionParameters"]!["properties"]!["region"] = new JsonObject { ["$ref"] = "#/$defs/region" };
        manifest["connectionParameters"]!["$defs"] = new JsonObject { ["region"] = new JsonObject { ["type"] = "string" } };
        Assert.True(Check(manifest).IsValid);
    }

    /// <summary>C12: the validator cannot fetch: nothing in its assembly references an HTTP client (a remote $ref is read as data and refused).</summary>
    [Fact]
    public void SchemaEvaluationNeverFetches()
    {
        var referenced = typeof(ConnectorManifestValidator).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain("System.Net.Http", referenced);
        Assert.DoesNotContain("System.Net.Sockets", referenced);
        var manifest = Valid();
        manifest["connectionParameters"]!["properties"]!["region"]!["$ref"] = "http://127.0.0.1:1/never";
        Assert.False(Check(manifest).IsValid);
    }

    /// <summary>C16: an icon must come from the fixed list; URLs, data URIs and SVG are refused.</summary>
    [Theory]
    [InlineData("https://evil.example/i.png")]
    [InlineData("data:image/svg+xml;base64,PHN2Zz4=")]
    [InlineData("<svg onload=alert(1)>")]
    [InlineData("nope")]
    public void RefusesIconUrls(string icon)
    {
        var manifest = Valid();
        manifest["display"]!["iconKey"] = icon;
        Assert.Contains(Check(manifest).Errors, e => e.Code == "ICON_KEY_INVALID");
    }

    /// <summary>C22: a connection parameter named like a secret, a password format or a write-only one is refused.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("apiKey")]
    [InlineData("clientSecret")]
    [InlineData("format")]
    [InlineData("writeOnly")]
    public void RefusesSecretConnectionParameters(string kind)
    {
        var manifest = Valid();
        var properties = manifest["connectionParameters"]!["properties"]!.AsObject();
        if (kind == "format")
        {
            properties["region"]!["format"] = "password";
        }
        else if (kind == "writeOnly")
        {
            properties["region"]!["writeOnly"] = true;
        }
        else
        {
            properties[kind] = new JsonObject { ["type"] = "string" };
        }

        Assert.Contains(Check(manifest).Errors, e => e.Code == "SECRET_PARAMETER");
    }

    /// <summary>C13: each limit passes at its boundary and fails one over.</summary>
    [Fact]
    public void Limits()
    {
        // operations: 200 pass, 201 fail
        JsonObject WithOperations(int count)
        {
            var m = Valid();
            var template = FirstOperation(m);
            var list = new JsonArray();
            for (var i = 0; i < count; i++)
            {
                var op = JsonNode.Parse(template.ToJsonString())!.AsObject();
                op["key"] = "op_" + i;
                list.Add(op);
            }

            m["operations"] = list;
            return m;
        }

        Assert.True(Check(WithOperations(200)).IsValid);
        Assert.Contains(Check(WithOperations(201)).Errors, e => e.Code == "TOO_MANY_OPERATIONS");

        // operation limit 1000 pass, 1001 fail
        var limit = Valid();
        FirstOperation(limit)["limit"] = 1000;
        Assert.True(Check(limit).IsValid);
        FirstOperation(limit)["limit"] = 1001;
        Assert.Contains(Check(limit).Errors, e => e.Code == "LIMIT_TOO_HIGH");

        // timeouts 30 pass, 31 fail
        var timeout = Valid();
        timeout["timeoutSeconds"] = 30;
        Assert.True(Check(timeout).IsValid);
        timeout["timeoutSeconds"] = 31;
        Assert.Contains(Check(timeout).Errors, e => e.Code == "TIMEOUT_TOO_HIGH");

        // rate limit may only lower the platform ceiling
        var rate = Valid();
        rate["rateLimits"]!["requestsPerMinute"] = 601;
        Assert.Contains(Check(rate).Errors, e => e.Code == "RATE_LIMIT_TOO_HIGH");

        // description 2000 pass, 2001 fail
        var description = Valid();
        FirstOperation(description)["description"] = new string('d', 2000);
        Assert.True(Check(description).IsValid);
        FirstOperation(description)["description"] = new string('d', 2001);
        Assert.Contains(Check(description).Errors, e => e.Code == "PROPERTY_LENGTH");

        // pattern 512 pass, 513 fail
        var pattern = Valid();
        FirstOperation(pattern)["parameters"]![0]!["pattern"] = new string('a', 512);
        Assert.True(Check(pattern).IsValid);
        FirstOperation(pattern)["parameters"]![0]!["pattern"] = new string('a', 513);
        Assert.Contains(Check(pattern).Errors, e => e.Code is "PATTERN_INVALID" or "PROPERTY_LENGTH");

        // an invalid pattern is refused
        FirstOperation(pattern)["parameters"]![0]!["pattern"] = "([unclosed";
        Assert.Contains(Check(pattern).Errors, e => e.Code == "PATTERN_INVALID");

        // schema properties 100 pass, 101 fail
        JsonObject WithProperties(int count)
        {
            var m = Valid();
            var props = new JsonObject();
            for (var i = 0; i < count; i++)
            {
                props["p" + i] = new JsonObject { ["type"] = "string" };
            }

            m["connectionParameters"] = new JsonObject { ["type"] = "object", ["properties"] = props };
            return m;
        }

        Assert.True(Check(WithProperties(100)).IsValid);
        Assert.Contains(Check(WithProperties(101)).Errors, e => e.Code == "SCHEMA_TOO_MANY_PROPERTIES");

        // schema depth 16 pass, 17 fail
        JsonObject WithDepth(int depth)
        {
            var m = Valid();
            JsonObject schema = new() { ["type"] = "string" };
            for (var i = 1; i < depth; i++)
            {
                schema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["n"] = schema } };
            }

            m["connectionParameters"] = schema;
            return m;
        }

        Assert.True(Check(WithDepth(16)).IsValid);
        Assert.Contains(Check(WithDepth(17)).Errors, e => e.Code == "SCHEMA_TOO_DEEP");

        // manifest size
        var big = Valid();
        big["display"]!["description"] = "x";
        var oversized = big.ToJsonString().Replace("\"x\"", "\"" + new string('x', ConnectorLimits.MaxManifestCharacters) + "\"");
        Assert.Contains(Validator.Validate(oversized, RegisteredEngines.HttpApiOnly).Errors, e => e.Code == "MANIFEST_TOO_LARGE");
    }

    /// <summary>C13: a catastrophic-looking pattern is compiled non-backtracking, so evaluating it against 50,000 characters takes well under a second.</summary>
    [Fact]
    public void PatternIsNonBacktracking()
    {
        var manifest = Valid();
        FirstOperation(manifest)["parameters"]![0]!["pattern"] = "(a+)+$";
        Assert.True(Check(manifest).IsValid);

        var schema = """{"type":"object","properties":{"v":{"type":"string","pattern":"(a+)+$"}}}""";
        var values = "{\"v\":\"" + new string('a', 50_000) + "!\"}";
        var clock = Stopwatch.StartNew();
        var errors = ConnectionParameterEvaluator.Validate(schema, values);
        clock.Stop();
        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
        Assert.Contains(errors, e => e.Code == "PARAMETER_PATTERN");
    }

    /// <summary>A declared path placeholder must exist in the template and every path parameter must be required.</summary>
    [Fact]
    public void PathParametersMustMatchThePlaceholders()
    {
        var manifest = Valid();
        FirstOperation(manifest)["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "extra", ["in"] = "path", ["type"] = "string", ["required"] = true });
        Assert.Contains(Check(manifest).Errors, e => e.Code == "PATH_PARAMETER_UNUSED");
        var optional = Valid();
        FirstOperation(optional)["parameters"]![0]!["required"] = false;
        Assert.Contains(Check(optional).Errors, e => e.Code == "PATH_PARAMETER_NOT_REQUIRED");
    }

    /// <summary>An unknown top-level property and identity-like data are refused: a manifest has no tenant, id or status.</summary>
    [Fact]
    public void RefusesUnknownProperties()
    {
        var manifest = Valid();
        manifest["tenantId"] = Guid.NewGuid().ToString();
        Assert.Contains(Check(manifest).Errors, e => e.Code == "UNKNOWN_PROPERTY" && e.Path == "$.tenantId");
    }

    /// <summary>C30: the derived tool schema declares the operation's parameters only, closed, with required, maxLength and enum.</summary>
    [Fact]
    public void DerivedToolSchema_IsClosedAndDeclaredParametersOnly()
    {
        var manifest = Valid();
        FirstOperation(manifest)["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "sort", ["in"] = "query", ["type"] = "string", ["enum"] = new JsonArray("asc", "desc") });
        var operation = Check(manifest).Manifest!.Operations[0];
        var schema = JsonNode.Parse(DefinitionToolSchemaDeriver.Derive(operation))!;
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(new[] { "id", "verbose", "sort" }, schema["properties"]!.AsObject().Select(p => p.Key).ToArray());
        Assert.Equal("id", Assert.Single(schema["required"]!.AsArray()).GetValue<string>());
        Assert.Equal(40, schema["properties"]!["id"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(2, schema["properties"]!["sort"]!["enum"]!.AsArray().Count);
    }

    /// <summary>The embedded schema resource is the committed document.</summary>
    [Fact]
    public void EmbeddedSchemaIsTheCommittedDocument()
    {
        var text = ConnectorManifestSchema.Text();
        var parsed = JsonNode.Parse(text)!;
        Assert.Equal("object", parsed["type"]!.GetValue<string>());
        Assert.NotNull(parsed["properties"]!["operations"]);
    }
}
