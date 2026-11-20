// File: ManifestTests.cs
// The shipped BrowserAutomation manifest (BE-C50) and its tie to the rest: exactly the 24 operations of threat model section 7.6 are declared Available and the other 10 Planned;
// the manifest's operations and schemas are the SAME as migration 0044's (so registration bumps no SchemaVersion); the shared "has a runtime" rule, the engine's constants and the
// manifest agree; and the registry decorator reports the connector type only when the engine is registered (so the catalog marks the operations Available only for a Runner that can run them).

using System.Text;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Manifests;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Catalog;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Manifest, rule and registry agreement.</summary>
public sealed class ManifestTests
{
    /// <summary>Reads the embedded Browser connector manifest as a connector definition.</summary>
    private static ConnectorDefinition Browser() =>
        Assert.Single(new EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == BrowserConstants.ConnectorType);

    /// <summary>The manifest declares 34 operations: exactly the 24 of section 7.6 Available, the other 10 Planned.</summary>
    [Fact]
    public void ExactlyTwentyFourOperationsAreAvailable()
    {
        var definition = Browser();
        Assert.Equal(BrowserConstants.EngineType, definition.EngineType);
        Assert.Equal(34, definition.Operations.Count);
        var available = definition.Operations.Where(o => o.Status == ConnectorOperationStatus.Available).Select(o => o.OperationKey).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var planned = definition.Operations.Where(o => o.Status == ConnectorOperationStatus.Planned).Select(o => o.OperationKey).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(BrowserConstants.AvailableOperationKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), available);
        Assert.Equal(BrowserConstants.PlannedOperationKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), planned);
        Assert.All(definition.Operations.Where(o => o.Risk == ConnectorOperationRisk.High), o => Assert.Equal(ConnectorOperationStatus.Planned, o.Status));
    }

    /// <summary>The shared rule, the engine constants and the manifest agree on which keys have a runtime.</summary>
    [Fact]
    public void RuleConstantsAndManifestAgree()
    {
        foreach (var operation in Browser().Operations)
        {
            var expected = operation.Status == ConnectorOperationStatus.Available;
            Assert.Equal(expected, ConnectorOperationRule.HasRuntime(BrowserConstants.ConnectorType, operation.OperationKey));
            Assert.Equal(expected, ConnectorOperationRule.IsBrowser(BrowserConstants.ConnectorType, operation.OperationKey));
            Assert.Equal(expected, BrowserConstants.HasRuntime(operation.OperationKey));
        }
    }

    /// <summary>The manifest's schemas equal migration 0044's as JSON (so a Runner start changes no SchemaVersion): every one of the 34 operations matches.</summary>
    [Fact]
    public void SchemasEqualTheMigrationSeed()
    {
        var lines = File.ReadAllLines(Path.Combine(FindRoot(), "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0044_Connectors_OperationsCatalog.sql"));
        foreach (var operation in Browser().Operations)
        {
            var marker = "(N'BrowserAutomation', N'" + operation.OperationKey + "',";
            var tokens = SqlStrings(lines.Single(l => l.Contains(marker, StringComparison.Ordinal)));
            var seed = JsonNode.Parse(tokens[5])!;
            var current = JsonNode.Parse(operation.InputSchemaJson)!;
            if (operation.Status == ConnectorOperationStatus.Available)
            {
                StripDocumentedExtensions(operation.OperationKey, current, seed); // the part 2 additions (session handle, secure field, upload target) are asserted in AvailableSchemasCarryTheDocumentedExtensions
            }

            Assert.True(JsonNode.DeepEquals(seed, current), "input schema differs: " + operation.OperationKey);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(tokens[6]), JsonNode.Parse(operation.OutputSchemaJson)), "output schema differs: " + operation.OperationKey);
            Assert.Equal(tokens[2], operation.DisplayName);
        }
    }

    /// <summary>The schemas of the Available operations carry the part 2 extensions: an optional sessionId on every operation that acts on an existing session, the secure reference's field
    /// and its Credential asset (build-destination-simplification), and the upload target.</summary>
    [Fact]
    public void AvailableSchemasCarryTheDocumentedExtensions()
    {
        foreach (var operation in Browser().Operations)
        {
            var properties = JsonNode.Parse(operation.InputSchemaJson)!["properties"]!.AsObject();
            var acts = operation.Status == ConnectorOperationStatus.Available && operation.OperationKey != "open_browser";
            Assert.Equal(acts, properties.ContainsKey("sessionId"));
            Assert.DoesNotContain("sessionId", (JsonNode.Parse(operation.InputSchemaJson)!["required"] as JsonArray)?.Select(n => n!.GetValue<string>()) ?? Array.Empty<string>());
        }

        var typeInto = JsonNode.Parse(Browser().Operations.Single(o => o.OperationKey == "type_into").InputSchemaJson)!;
        Assert.Equal(new[] { "username", "password" }, typeInto["properties"]!["secureTextRef"]!["properties"]!["field"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        var secureRef = typeInto["properties"]!["secureTextRef"]!;
        Assert.Equal(new[] { "credentialAsset", "field" }, secureRef["properties"]!.AsObject().Select(p => p.Key).ToArray()); // a Credential asset, no scope name (deliverable 4)
        Assert.Equal(new[] { "credentialAsset" }, secureRef["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.False(secureRef["additionalProperties"]!.GetValue<bool>());
        var upload = JsonNode.Parse(Browser().Operations.Single(o => o.OperationKey == "upload_file").InputSchemaJson)!;
        Assert.NotNull(upload["properties"]!["target"]);
        Assert.NotNull(upload["$defs"]!["target"]);
        Assert.Equal("string", JsonNode.Parse(Browser().Operations.Single(o => o.OperationKey == "open_browser").OutputSchemaJson)!["properties"]!["sessionId"]!["type"]!.GetValue<string>());
    }

    /// <summary>Removes the documented part 2 additions from a current schema (and the descriptions they reworded) so it can be compared with the 0044 seed.</summary>
    private static void StripDocumentedExtensions(string key, JsonNode current, JsonNode seed)
    {
        var properties = current["properties"]!.AsObject();
        properties.Remove("sessionId");
        if (key == "type_into")
        {
            // build-destination-simplification deliverable 4: the reference names a Credential asset (credentialAsset) instead of a scope, so the whole reference is the documented change
            properties["secureTextRef"] = seed["properties"]!["secureTextRef"]!.DeepClone();
        }

        if (key == "upload_file")
        {
            properties.Remove("target");
            current.AsObject().Remove("$defs");
            properties["fileRefs"]!["description"] = seed["properties"]!["fileRefs"]!["description"]!.DeepClone();
        }
    }

    /// <summary>Reads the N'...' string literals of one SQL VALUES line, undoing the doubled apostrophes.</summary>
    private static List<string> SqlStrings(string line)
    {
        var result = new List<string>();
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != 'N' || i + 1 >= line.Length || line[i + 1] != '\'')
            {
                continue;
            }

            var builder = new StringBuilder();
            i += 2;
            while (i < line.Length)
            {
                if (line[i] == '\'' && i + 1 < line.Length && line[i + 1] == '\'')
                {
                    builder.Append('\'');
                    i += 2;
                    continue;
                }

                if (line[i] == '\'')
                {
                    break;
                }

                builder.Append(line[i++]);
            }

            result.Add(builder.ToString());
        }

        return result;
    }

    /// <summary>Finds the repository root from the test build folder.</summary>
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("root");
    }

    private sealed class InnerRegistry : IConnectorRegistry
    {
        /// <summary>No connector can be created: throws.</summary>
        public IToolConnector CreateConnector(string connectorType) => throw new KeyNotFoundException();

        /// <summary>Reports only HttpApi as registered.</summary>
        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    /// <summary>The decorator reports BrowserAutomation only when the engine is registered, and never constructs a connector for it.</summary>
    [Fact]
    public void RegistryReportsTheTypeOnlyWhenRegistered()
    {
        var engine = new FakeBrowserEngine();
        var registered = new BrowserEngineRegistration(engine, new BrowserEngineOptions { Enabled = true }, _ => null, NullLogger<BrowserEngineRegistration>.Instance);
        var unregistered = new BrowserEngineRegistration(engine, new BrowserEngineOptions { Enabled = true }, name => name == "PWDEBUG" ? "1" : null, NullLogger<BrowserEngineRegistration>.Instance);
        var with = new BrowserAwareConnectorRegistry(new InnerRegistry(), registered);
        var without = new BrowserAwareConnectorRegistry(new InnerRegistry(), unregistered);
        Assert.Contains("BrowserAutomation", with.GetRegisteredConnectorTypes());
        Assert.Contains("HttpApi", with.GetRegisteredConnectorTypes());
        Assert.DoesNotContain("BrowserAutomation", without.GetRegisteredConnectorTypes());
        Assert.Throws<KeyNotFoundException>(() => with.CreateConnector("BrowserAutomation"));
    }
}
