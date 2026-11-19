// File: ConnectorManifestParserTests.cs
// Tests of the connector manifest loader and its validating parser, on the REAL embedded HttpApi manifest and on mutations of
// its text (no mocks): the shipped manifest parses into the definition the catalog expects, and each rule of the parser (key
// format, enum names, schema structure, unknown properties, versions, aggregation of every problem) refuses what it should.

using System.Text.Json;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Manifests;

namespace AgentPlatform.AgentToolkit.Tests.Manifests;

/// <summary>Tests for <see cref="ConnectorManifestParser"/> and <see cref="EmbeddedConnectorDefinitionSource"/>.</summary>
public sealed class ConnectorManifestParserTests
{
    /// <summary>Reads the text of the embedded HttpApi manifest, exactly as shipped.</summary>
    /// <returns>The manifest JSON text.</returns>
    internal static string HttpApiManifestText()
    {
        var assembly = typeof(EmbeddedConnectorDefinitionSource).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith(".Manifests.HttpApi.connector.json", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    /// <summary>The shipped HttpApi manifest becomes the definition the catalog expects: identity, engine, one Available request operation with data schemas.</summary>
    [Fact]
    public void EmbeddedHttpApiManifest_ParsesIntoTheExpectedDefinition()
    {
        var definition = Assert.Single(new EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == "HttpApi");

        Assert.Equal("HttpApi", definition.ConnectorType);
        Assert.Equal("Generic HTTP/REST API", definition.DisplayName);
        Assert.Equal("1.0.0", definition.Version);
        Assert.Equal("HttpApi", definition.EngineType);
        Assert.Empty(definition.Capabilities);
        // build-connector-framework: the Builtin 'definition' operation (Read) sits beside the legacy 'request' operation.
        Assert.Equal(new[] { "request", "definition" }, definition.Operations.Select(o => o.OperationKey).ToArray());
        var definitionOperation = definition.Operations.Single(o => o.OperationKey == "definition");
        Assert.Equal(ConnectorOperationStatus.Available, definitionOperation.Status);
        Assert.Equal(ConnectorOperationSideEffect.Read, definitionOperation.SideEffect);
        Assert.True(definitionOperation.IsInternal);
        Assert.False(definition.Operations.Single(o => o.OperationKey == "request").IsInternal);
        var request = definition.Operations.Single(o => o.OperationKey == "request");
        Assert.Equal("request", request.OperationKey);
        Assert.Equal(ConnectorOperationStatus.Available, request.Status);
        Assert.Equal(ConnectorOperationSideEffect.Write, request.SideEffect);
        Assert.Equal(ConnectorOperationRisk.Normal, request.Risk);
        Assert.Equal("1.0.0", request.MinConnectorVersion);
        Assert.False(string.IsNullOrWhiteSpace(request.CredentialScopeHint));

        using var input = JsonDocument.Parse(request.InputSchemaJson);
        var config = input.RootElement.GetProperty("x-operationConfigSchema");
        Assert.Equal(
            new[] { "GET", "HEAD", "DELETE", "POST", "PUT", "PATCH" },
            config.GetProperty("properties").GetProperty("method").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(
            new[] { "query", "body" },
            config.GetProperty("properties").GetProperty("argumentMapping").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(new[] { "method", "url" }, config.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
        using var output = JsonDocument.Parse(request.OutputSchemaJson);
        Assert.Equal("integer", output.RootElement.GetProperty("properties").GetProperty("statusCode").GetProperty("type").GetString());
    }

    /// <summary>The shipped Documents manifest: one Available, Read, Normal read_document operation, no credential hint, a closed input schema that requires artifactId, and exactly the connectors the platform ships.</summary>
    [Fact]
    public void EmbeddedDocumentsManifest_ParsesIntoTheExpectedDefinition()
    {
        var all = new EmbeddedConnectorDefinitionSource().GetDefinitions();
        Assert.Equal(new[] { "BrowserAutomation", "Documents", "HttpApi", "Relational" }, all.Select(d => d.ConnectorType).OrderBy(t => t, StringComparer.Ordinal).ToArray()); // build-data-engine-relational added Relational; build-browser-engine added BrowserAutomation.

        var definition = Assert.Single(all, d => d.ConnectorType == "Documents");
        var operation = Assert.Single(definition.Operations);

        Assert.Equal("read_document", operation.OperationKey);
        Assert.Equal(ConnectorOperationStatus.Available, operation.Status);
        Assert.Equal(ConnectorOperationSideEffect.Read, operation.SideEffect);
        Assert.Equal(ConnectorOperationRisk.Normal, operation.Risk);
        Assert.False(operation.IsInternal);
        Assert.True(string.IsNullOrWhiteSpace(operation.CredentialScopeHint));
        using var input = JsonDocument.Parse(operation.InputSchemaJson);
        Assert.Equal(JsonValueKind.False, input.RootElement.GetProperty("additionalProperties").ValueKind);
        Assert.Equal(new[] { "artifactId" }, input.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(new[] { "artifactId", "includeTables", "maxPages" }, input.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>The loader finds no definition in an assembly with no embedded manifests rather than failing.</summary>
    [Fact]
    public void AssemblyWithNoManifests_YieldsNoDefinitions() =>
        Assert.Empty(new EmbeddedConnectorDefinitionSource(typeof(ConnectorManifestParserTests).Assembly).GetDefinitions());

    /// <summary>Each broken manifest is refused with a message naming the problem and the manifest.</summary>
    [Theory]
    [InlineData("\"key\": \"request\"", "\"key\": \"Request\"", "must match ^[a-z0-9_]+$")]
    [InlineData("\"key\": \"request\"", "\"key\": \"a b\"", "must match ^[a-z0-9_]+$")]
    [InlineData("\"key\": \"request\"", "\"key\": \"\"", "must not be blank")]
    [InlineData("\"sideEffect\": \"Write\"", "\"sideEffect\": \"Sometimes\"", "sideEffect of operation 'request' must be one of")]
    [InlineData("\"risk\": \"Normal\"", "\"risk\": \"normal\"", "risk of operation 'request' must be one of")]
    [InlineData("\"status\": \"Available\"", "\"status\": \"available\"", "status of operation 'request' must be one of")]
    [InlineData("\"status\": \"Available\"", "\"status\": 0", "status of operation 'request' must be one of")]
    [InlineData("\"platformFeatures\": []", "\"platformFeatures\": [\"Telepathy\"]", "Unknown platform feature")]
    [InlineData("\"manifestVersion\": 1", "\"manifestVersion\": 2", "manifestVersion must be 1")]
    [InlineData("\"connectorType\": \"HttpApi\"", "\"connectorType\": \"Http Api\"", "connectorType may contain only")]
    [InlineData("\"engineType\": \"HttpApi\"", "\"engineType\": \"\"", "engineType of manifest must not be blank")]
    [InlineData("\"sortOrder\": 10", "\"sortOrder\": \"ten\"", "sortOrder of operation 'request' must be an integer")]
    [InlineData("\"minConnectorVersion\": \"1.0.0\"", "\"minConnectorVersion\": \"\"", "minConnectorVersion of operation 'request' must not be blank")]
    [InlineData("\"engineType\": \"HttpApi\",", "\"engineType\": \"HttpApi\", \"surprise\": true,", "Unknown manifest property 'surprise'")]
    [InlineData("\"sortOrder\": 10,", "\"sortOrder\": 10, \"binding\": {},", "Unknown property 'binding'")]
    [InlineData("\"type\": \"object\",\n        \"additionalProperties\": true", "\"type\": \"str\",\n        \"additionalProperties\": true", "is not a JSON Schema type")]
    [InlineData("\"required\": [ \"method\", \"url\" ]", "\"required\": \"method\"", "must be an array of strings")]
    [InlineData("\"enum\": [ \"query\", \"body\" ]", "\"enum\": []", "must be a non-empty array")]
    [InlineData("\"properties\": {\n            \"method\"", "\"properties\": 5,\n          \"unused\": {\n            \"method\"", "must be an object of schemas")]
    public void BrokenManifest_IsRefusedWithAClearMessage(string find, string replace, string expected)
    {
        var text = HttpApiManifestText().Replace("\r\n", "\n");
        Assert.Contains(find, text);

        var error = Assert.Throws<ConnectorManifestException>(() => ConnectorManifestParser.Parse(text.Replace(find, replace), "test.connector.json"));

        Assert.Contains(expected, string.Join(" | ", error.Errors));
        Assert.Contains("test.connector.json", error.Message);
    }

    /// <summary>The optional "internal" flag defaults to false, reads true, and a non-boolean is refused.</summary>
    [Fact]
    public void InternalFlag_DefaultsFalse_ReadsTrue_AndMustBeABoolean()
    {
        var text = HttpApiManifestText().Replace("\r\n", "\n");
        var withoutFlag = text.Replace("      \"internal\": true,\n", string.Empty, StringComparison.Ordinal);
        Assert.NotEqual(text, withoutFlag);
        Assert.All(ConnectorManifestParser.Parse(withoutFlag, "a.connector.json").Operations, o => Assert.False(o.IsInternal));

        var flagged = ConnectorManifestParser.Parse(text.Replace("\"sortOrder\": 10,", "\"sortOrder\": 10, \"internal\": true,", StringComparison.Ordinal), "b.connector.json");
        Assert.True(flagged.Operations.Single(o => o.OperationKey == "request").IsInternal);

        var bad = Assert.Throws<ConnectorManifestException>(() =>
            ConnectorManifestParser.Parse(text.Replace("\"sortOrder\": 10,", "\"sortOrder\": 10, \"internal\": \"yes\",", StringComparison.Ordinal), "c.connector.json"));
        Assert.Contains("internal of operation 'request' must be true or false", string.Join(" | ", bad.Errors));
    }

    /// <summary>Text that is not JSON, not an object, or has no operations array is refused.</summary>
    [Theory]
    [InlineData("{ not json", "Not valid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("{\"manifestVersion\":1,\"connectorType\":\"X\",\"displayName\":\"X\",\"version\":\"1\",\"engineType\":\"X\"}", "operations must be an array")]
    public void NonManifestText_IsRefused(string text, string expected)
    {
        var error = Assert.Throws<ConnectorManifestException>(() => ConnectorManifestParser.Parse(text, "bad.connector.json"));

        Assert.Contains(expected, string.Join(" | ", error.Errors));
    }

    /// <summary>Two operations with the same key are refused, and every problem in one manifest is reported together.</summary>
    [Fact]
    public void DuplicateKeys_AndSeveralProblems_AreAllReported()
    {
        var text = HttpApiManifestText().Replace("\r\n", "\n");
        var operationStart = text.IndexOf("    {\n      \"key\": \"request\"", StringComparison.Ordinal);
        var operationEnd = text.LastIndexOf("    }\n  ]", StringComparison.Ordinal) + "    }".Length;
        var operation = text[operationStart..operationEnd];
        var twice = text[..operationEnd] + ",\n" + operation + text[operationEnd..];

        var duplicate = Assert.Throws<ConnectorManifestException>(() => ConnectorManifestParser.Parse(twice, "dup.connector.json"));
        Assert.Contains("declared twice", string.Join(" | ", duplicate.Errors));

        var broken = text.Replace("\"status\": \"Available\"", "\"status\": \"x\"").Replace("\"risk\": \"Normal\"", "\"risk\": \"y\"");
        var several = Assert.Throws<ConnectorManifestException>(() => ConnectorManifestParser.Parse(broken, "many.connector.json"));
        Assert.True(several.Errors.Count >= 2);
        Assert.Contains(several.Errors, e => e.StartsWith("status", StringComparison.Ordinal));
        Assert.Contains(several.Errors, e => e.StartsWith("risk", StringComparison.Ordinal));
    }

    /// <summary>A platform feature the manifest lists becomes a capability on the definition.</summary>
    [Fact]
    public void PlatformFeatures_BecomeCapabilities()
    {
        var text = HttpApiManifestText().Replace("\"platformFeatures\": []", "\"platformFeatures\": [ \"Screenshot\", \"FileUpload\" ]");

        var definition = ConnectorManifestParser.Parse(text, "features.connector.json");

        Assert.Equal(new[] { ConnectorCapabilityKind.Screenshot, ConnectorCapabilityKind.FileUpload }, definition.Capabilities.ToArray());
    }

    /// <summary>The definition itself refuses an operation of another connector, a malformed key, and a duplicate key, whoever builds it.</summary>
    [Fact]
    public void ConnectorDefinition_RefusesBadOperations()
    {
        ConnectorOperation Op(string connector, string key) => new(
            connector, key, "n", "c", "d", "{}", "{}", ConnectorOperationSideEffect.Read, null, ConnectorOperationRisk.Normal, ConnectorOperationStatus.Available, "1.0.0", 0);

        Assert.Throws<ArgumentException>(() => new ConnectorDefinition("A", "A", "1", Array.Empty<ConnectorCapabilityKind>(), "E", new[] { Op("B", "k") }));
        Assert.Throws<ArgumentException>(() => new ConnectorDefinition("A", "A", "1", Array.Empty<ConnectorCapabilityKind>(), "E", new[] { Op("A", "Bad-Key") }));
        Assert.Throws<ArgumentException>(() => new ConnectorDefinition("A", "A", "1", Array.Empty<ConnectorCapabilityKind>(), "E", new[] { Op("A", "k"), Op("A", "k") }));
        var fine = new ConnectorDefinition("A", "A", "1", Array.Empty<ConnectorCapabilityKind>(), null, new[] { Op("A", "k_1") });
        Assert.Equal("A", fine.EngineType); // no engine named: the connector type, as before engines were named
    }
}
