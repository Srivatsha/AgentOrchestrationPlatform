// File: OperationKeyGuard.cs
// SE-B10 (project connections part b, D5): the Application-layer entry of the "an operation key keeps its meaning" rule. It is PURE (no database, no I/O): it parses a candidate manifest and
// the manifests of every version that was ever published (PublishedAt set, oldest first) with the shared Relational manifest parser, and asks OperationVersionRules.Check (RelationalEngine
// Application) for violations. A violation is a 400 OPERATION_KEY_REUSED with the key and a fixed reason word (never SQL or content). The stores call it INSIDE their transactions, under the
// definition row lock, on every path that writes a Relational Draft or publishes a Relational version: the data routes and the wizard save (SqlConnectionWizardStore), the legacy definition
// routes (SqlConnectorDefinitionStore draft save, import and publish). A manifest that is not a Relational manifest, or that does not parse, is not this rule's business (the manifest
// validators refuse it separately), so it is skipped here. HTTP definitions are not covered by this chunk (owner question 7: R-P1 stays open for them).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Applies the SE-B10 key rule to manifests.</summary>
public static class OperationKeyGuard
{
    /// <summary>Parses a Relational manifest's operations; null when the text is not a parseable Relational manifest.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>The parsed operations, or null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read engine and provider from the root (anything but engine Relational returns null).
    /// 2. Parse with the shared parser, accepting the manifest's own provider and no statement validator (this rule compares content; the validators run elsewhere).
    /// 3. A parse failure returns null.
    /// </remarks>
    public static IReadOnlyList<RelationalOperationSpec>? ParseOperations(string? manifestJson)
    {
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(manifestJson, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("engine", out var engine) || engine.ValueKind != JsonValueKind.String || engine.GetString() != RelationalConstants.EngineType
                || !root.TryGetProperty("provider", out var provider) || provider.ValueKind != JsonValueKind.String || provider.GetString() is not { Length: > 0 } providerName)
            {
                return null;
            }

            var parsed = RelationalManifestParser.Parse(manifestJson, new HashSet<string>(StringComparer.Ordinal) { providerName });
            return parsed.Manifest?.Operations;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Checks a candidate manifest against every previously published manifest of the definition.</summary>
    /// <param name="publishedManifestsOldestFirst">The manifests of every version with PublishedAt set, oldest first.</param>
    /// <param name="candidateManifestJson">The manifest about to be saved or published.</param>
    /// <returns>The check result, or null when the candidate is not a Relational manifest (the rule does not apply).</returns>
    /// <remarks>Steps: parse the candidate (null skips the rule); parse each published manifest and drop the ones that do not parse; call the shared rule.</remarks>
    public static OperationVersionCheckResult? Check(IReadOnlyList<string> publishedManifestsOldestFirst, string candidateManifestJson)
    {
        ArgumentNullException.ThrowIfNull(publishedManifestsOldestFirst);
        var candidate = ParseOperations(candidateManifestJson);
        if (candidate is null)
        {
            return null;
        }

        var published = publishedManifestsOldestFirst.Select(ParseOperations).Where(o => o is not null).Select(o => o!).ToList();
        return OperationVersionRules.Check(published, candidate);
    }

    /// <summary>Throws 400 OPERATION_KEY_REUSED when the candidate reuses a published key with other content.</summary>
    /// <param name="publishedManifestsOldestFirst">The manifests of every version with PublishedAt set, oldest first.</param>
    /// <param name="candidateManifestJson">The manifest about to be saved or published.</param>
    /// <exception cref="AgentCatalogValidationException">A key was reused; the details carry the key and a fixed reason word, never SQL or content.</exception>
    /// <remarks>Steps: run <see cref="Check"/>; when it has violations throw one coded exception listing them (at most 100).</remarks>
    public static void ThrowIfReused(IReadOnlyList<string> publishedManifestsOldestFirst, string candidateManifestJson)
    {
        var result = Check(publishedManifestsOldestFirst, candidateManifestJson);
        if (result is null || result.IsAllowed)
        {
            return;
        }

        throw new AgentCatalogValidationException(
            OperationVersionRules.KeyReused,
            result.Violations.Take(100).Select(v => new ValidationDetail(v.Code, "$.operations[" + v.Key + "]", "This key was approved earlier with different content (" + v.Reason + "); save it under a new key.")).ToList());
    }
}
