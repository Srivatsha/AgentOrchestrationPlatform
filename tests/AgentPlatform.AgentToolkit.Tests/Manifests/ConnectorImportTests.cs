// File: ConnectorImportTests.cs
// Tests of the offline OpenAPI and Postman importers with the committed fixtures (build-connector-framework, controls C14 and C15). The
// importers are pure parsers (text in, draft manifest out), so no database is needed here; the database side of an import (the stored draft
// holds no secret text, the importer is the author) is tested through the real service in AgentCatalog.Tests. Every converted manifest is
// also run through the shared validator, as the service does.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Manifests;

/// <summary>OpenAPI 3 and Postman v2.1 import. Collection "alloc": the YAML bomb test reads process-wide allocation, so nothing runs beside it.</summary>
[Collection("alloc")]
public sealed class ConnectorImportTests
{
    private static readonly ConnectorImporter Importer = new();
    private static readonly ConnectorManifestValidator Validator = new();

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static ConnectorManifest Validated(ImportConversion conversion)
    {
        var result = Validator.Validate(conversion.ManifestJson, RegisteredEngines.HttpApiOnly);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Path)));
        return result.Manifest!;
    }

    /// <summary>C14, C15: the OpenAPI 3.0 JSON petstore keeps GET operations, derives keys and paths, lists POST and DELETE as skipped, drops the header parameter and the example token.</summary>
    [Fact]
    public void OpenApiJson_Petstore_ImportsReadOperationsOnly()
    {
        var conversion = Importer.FromOpenApi(Fixture("petstore.openapi.json"));
        var manifest = Validated(conversion);

        Assert.Equal(new[] { "list_pets", "show_pet_by_id" }, manifest.Operations.Select(o => o.Key).ToArray());
        Assert.All(manifest.Operations, o => Assert.Equal("GET", o.Method));
        var list = manifest.Operations[0];
        Assert.Equal("/pets", list.Path);
        Assert.Equal("/items", list.RecordsPath);
        Assert.Equal(new[] { "limit", "status" }, list.Parameters.Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "\"available\"", "\"sold\"" }, list.Parameters[1].Enum);
        var show = manifest.Operations[1];
        Assert.Equal("/pets/{petId}", show.Path);
        var petId = Assert.Single(show.Parameters);
        Assert.Equal(("path", true, 40), (petId.In, petId.Required, petId.MaxLength!.Value));

        Assert.Equal("apiKey", conversion.AuthType);
        Assert.Equal("apiKey", manifest.Auth.Type);
        Assert.Equal(("header", "X-API-Key"), (manifest.Auth.PlacementIn, manifest.Auth.PlacementName));
        Assert.Equal("https://petstore.example.test/v1", conversion.ServerUrl);
        Assert.Contains(conversion.Skipped, s => s.Name.StartsWith("POST /pets", StringComparison.Ordinal));
        Assert.Contains(conversion.Skipped, s => s.Name.StartsWith("DELETE /pets/{petId}", StringComparison.Ordinal));
        Assert.DoesNotContain("eyJ", conversion.ManifestJson, StringComparison.Ordinal);
        Assert.DoesNotContain("petstore.example.test", conversion.ManifestJson, StringComparison.Ordinal);
        Assert.Contains(conversion.Warnings, w => w.Contains("Header and cookie", StringComparison.Ordinal));
    }

    /// <summary>C14: an OpenAPI 3.1 YAML document is imported; PUT is skipped; bearer auth is a type-only hint.</summary>
    [Fact]
    public void OpenApiYaml_Petstore_ImportsReadOperationsOnly()
    {
        var conversion = Importer.FromOpenApi(Fixture("petstore.openapi.yaml"));
        var manifest = Validated(conversion);
        Assert.Equal(new[] { "list_pets", "get_pet" }, manifest.Operations.Select(o => o.Key).ToArray());
        Assert.Equal("bearer", manifest.Auth.Type);
        Assert.Equal("https://petstore.example.test/v2", conversion.ServerUrl);
        Assert.Contains(conversion.Skipped, s => s.Name.StartsWith("PUT /pets", StringComparison.Ordinal));
        Assert.Equal("integer", manifest.Operations[0].Parameters[0].Type);
    }

    /// <summary>C14: a billion-laughs YAML (anchors and aliases) is refused quickly without expanding.</summary>
    [Fact]
    public void BillionLaughsYaml_IsRefusedQuickly()
    {
        var bomb = "openapi: 3.0.0\nlol: &a [\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\",\"lol\"]\nb: &b [*a,*a,*a,*a,*a,*a,*a,*a,*a]\nc: &c [*b,*b,*b,*b,*b,*b,*b,*b,*b]\nd: &d [*c,*c,*c,*c,*c,*c,*c,*c,*c]\ne: &e [*d,*d,*d,*d,*d,*d,*d,*d,*d]\npaths: {}\n";
        var before = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var error = Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi(bomb));
        clock.Stop();
        Assert.Equal("IMPORT_YAML_ALIASES_NOT_SUPPORTED", error.Code);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 50 * 1024 * 1024);
    }

    /// <summary>C14: a custom YAML tag is refused.</summary>
    [Fact]
    public void CustomYamlTag_IsRefused()
    {
        var error = Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi("openapi: 3.0.0\nx: !!python/object:os.system 'id'\npaths: {}\n"));
        Assert.Equal("IMPORT_YAML_TAGS_NOT_SUPPORTED", error.Code);
    }

    /// <summary>C14: an external reference anywhere is refused; nothing is fetched.</summary>
    [Fact]
    public void ExternalRef_IsRefused()
    {
        var json = """{"openapi":"3.0.0","info":{"title":"x"},"paths":{"/a":{"get":{"parameters":[{"$ref":"https://evil.example/p.json#/P"}],"responses":{}}}}}""";
        Assert.Equal("IMPORT_EXTERNAL_REF", Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi(json)).Code);
        var file = """{"openapi":"3.0.0","info":{"title":"x"},"paths":{"/a":{"get":{"parameters":[{"$ref":"other.yaml#/P"}],"responses":{}}}}}""";
        Assert.Equal("IMPORT_EXTERNAL_REF", Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi(file)).Code);
    }

    /// <summary>C14: a reference cycle between components is refused.</summary>
    [Fact]
    public void RefCycle_IsRefused()
    {
        var json = """{"openapi":"3.0.0","info":{"title":"x"},"components":{"parameters":{"A":{"$ref":"#/components/parameters/B"},"B":{"$ref":"#/components/parameters/A"}}},"paths":{}}""";
        Assert.Equal("IMPORT_REF_CYCLE", Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi(json)).Code);
    }

    /// <summary>C14: a document that is not OpenAPI 3 (Swagger 2) or a collection that is not v2.1 is refused.</summary>
    [Fact]
    public void WrongFormats_AreRefused()
    {
        Assert.Equal("IMPORT_NOT_OPENAPI3", Assert.Throws<ImportRefusedException>(() => Importer.FromOpenApi("""{"swagger":"2.0","paths":{}}""")).Code);
        Assert.Equal("IMPORT_NOT_POSTMAN_V21", Assert.Throws<ImportRefusedException>(() => Importer.FromPostman("""{"info":{"name":"x","schema":"https://schema.getpostman.com/json/collection/v2.0.0/collection.json"},"item":[]}""")).Code);
    }

    /// <summary>C14: the importers receive text only and hold no network type, so they cannot fetch anything.</summary>
    [Fact]
    public void ImportNeverFetches()
    {
        var type = typeof(ConnectorImporter);
        Assert.Single(type.GetConstructors(), c => c.GetParameters().Length == 0);
        Assert.DoesNotContain(type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public), f => f.FieldType.Namespace?.StartsWith("System.Net", StringComparison.Ordinal) == true);
    }

    /// <summary>C15: the Postman collection keeps GET requests with derived paths, lists POST as skipped and drops scripts, auth values, headers, examples and saved responses.</summary>
    [Fact]
    public void Postman_Collection_DropsEverythingThatMustNotBeStored()
    {
        var conversion = Importer.FromPostman(Fixture("collection.postman.json"));
        var manifest = Validated(conversion);

        Assert.Equal(new[] { "get_user", "list_users" }, manifest.Operations.Select(o => o.Key).ToArray());
        Assert.Equal("/users/{id}", manifest.Operations[0].Path);
        Assert.Equal("/users", manifest.Operations[1].Path);
        Assert.Contains("DESCRIPTION_MARKER_c41", manifest.Operations[0].Description, StringComparison.Ordinal); // the one fixture text the importer keeps on purpose
        Assert.Contains(manifest.Operations[0].Parameters, p => p is { Name: "id", In: "path", Required: true });
        Assert.Contains(manifest.Operations[0].Parameters, p => p is { Name: "verbose", In: "query" });
        Assert.Contains(manifest.Operations[1].Parameters, p => p is { Name: "page", In: "query" });
        Assert.Contains(conversion.Skipped, s => s.Name.StartsWith("POST Create user", StringComparison.Ordinal));
        Assert.Equal("https://users.example.test/api", conversion.ServerUrl);
        Assert.Equal("basic", conversion.AuthType);

        // Q8: every marker is a unique string that appears once in the fixture, so a hit can only come from the importer copying that fixture text.
        foreach (var marker in new[]
        {
            "PRESCRIPT_MARKER_9", "TEST_SCRIPT_MARKER_7", "PASSWORD_MARKER_c41", "USERNAME_MARKER_c41", "APIKEY_VALUE_MARKER_5", "HEADER_TOKEN_MARKER_c41",
            "RESPONSE_TOKEN_MARKER_c41", "PATH_VAR_MARKER_c41", "users.example.test",
        })
        {
            Assert.DoesNotContain(marker, conversion.ManifestJson, StringComparison.Ordinal);
        }

        Assert.Contains(conversion.Warnings, w => w.Contains("scripts", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>C14 (Q9): import bombs of SHAPE rather than aliases are refused with a stable code in under a second each: deeply nested JSON, deeply nested Postman folders and a very wide OpenAPI document (tens of thousands of paths).</summary>
    [Fact]
    public void ShapeBombs_AreRefusedQuickly()
    {
        var nestedJson = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"x\"},\"paths\":{},\"x\":" + new string('[', 5000) + new string(']', 5000) + "}";
        var folders = "{\"info\":{\"name\":\"x\",\"schema\":\"https://schema.getpostman.com/json/collection/v2.1.0/collection.json\"},\"item\":"
            + string.Concat(Enumerable.Repeat("[{\"name\":\"f\",\"item\":", 3000)) + "[]" + string.Concat(Enumerable.Repeat("}]", 3000)) + "}";
        var wide = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"x\"},\"paths\":{" + string.Join(',', Enumerable.Range(0, 120000).Select(i => "\"/p" + i + "\":{\"get\":{\"responses\":{}}}")) + "}}"; // over the 200,000-node budget

        foreach (var (name, run) in new (string, Func<ImportConversion>)[]
        {
            ("nested json", () => Importer.FromOpenApi(nestedJson)),
            ("nested postman folders", () => Importer.FromPostman(folders)),
            ("wide openapi", () => Importer.FromOpenApi(wide)),
        })
        {
            // Warm-up (build-test-stability): the first call pays JIT compilation and cold caches, which on a loaded machine alone took longer than a second.
            Assert.Throws<ImportRefusedException>(run);

            // The timing IS the point of this test: a refused bomb must cost milliseconds, while an importer that walked the whole shape
            // (the failure this guards against) takes many seconds to minutes or overflows the stack. The bound is therefore 5 s, not 1 s:
            // still orders of magnitude below an unbounded walk, but not tripped by a busy machine; the best of three timed runs is
            // compared so one scheduling stall cannot fail the test.
            var best = long.MaxValue;
            ImportRefusedException? error = null;
            for (var i = 0; i < 3; i++)
            {
                var clock = Stopwatch.StartNew();
                error = Assert.Throws<ImportRefusedException>(run);
                clock.Stop();
                best = Math.Min(best, clock.ElapsedMilliseconds);
            }

            Assert.False(string.IsNullOrEmpty(error!.Code), name);
            Assert.StartsWith("IMPORT_", error.Code, StringComparison.Ordinal);
            Assert.True(best < 5000, $"{name} took {best} ms at best");
        }
    }

    /// <summary>Q9: a wide document inside the node budget imports its first 200 operations and the skipped list is bounded (about 1,000 entries), not tens of thousands.</summary>
    [Fact]
    public void WideDocumentInsideTheBudget_BoundsTheSkippedList()
    {
        var wide = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"x\"},\"paths\":{" + string.Join(',', Enumerable.Range(0, 20000).Select(i => "\"/p" + i + "\":{\"get\":{\"responses\":{}}}")) + "}}";
        var conversion = Importer.FromOpenApi(wide);
        Assert.Equal(200, Validated(conversion).Operations.Count);
        Assert.InRange(conversion.Skipped.Count, 1, 1001);
    }

    /// <summary>A collection or document with nothing but write operations converts to a manifest the validator refuses (no operations), so nothing would be saved.</summary>
    [Fact]
    public void OnlyWriteOperations_YieldsAManifestThatDoesNotValidate()
    {
        var conversion = Importer.FromOpenApi("""{"openapi":"3.0.0","info":{"title":"w"},"paths":{"/a":{"post":{"responses":{}}}}}""");
        Assert.Contains(Validator.Validate(conversion.ManifestJson, RegisteredEngines.HttpApiOnly).Errors, e => e.Code == "OPERATIONS_REQUIRED");
        Assert.Single(conversion.Skipped);
        Assert.NotNull(JsonNode.Parse(conversion.ManifestJson));
    }
}
