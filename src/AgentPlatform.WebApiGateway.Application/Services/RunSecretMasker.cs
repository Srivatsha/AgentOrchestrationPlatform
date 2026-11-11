// File: RunSecretMasker.cs
// build-asset-secrets: the real IRunSecretMasker and its factory. A secret asset's value is write-only:
// the Assets API never returns it, so run payloads must not hand it back either. The Agent Runner
// substitutes asset values into node properties, so the value sits in the engine history (the node's
// input and output, error messages). This masks it by VALUE before the existing redactor runs.
//
// Which values: the run's own recorded asset snapshot says which names it bound and what each held; the
// secret set is the names the snapshot marks secret, plus the names that are flagged secret in the tenant
// NOW (a run that started before the flag was set recorded IsSecret false, and must be masked too). The
// value is the snapshot's (what the run actually saw), never a fresh read of the asset.
//
// Fail closed everywhere: an unreadable snapshot, a failed name lookup, or an exception while masking
// makes the masker withhold (return null for) every non-empty payload. No log line carries a value or a
// payload; only counts and the exception type.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunSecretMasker"/>: masks a fixed set of secret values, or withholds everything when it is a failed-closed instance.</summary>
public sealed class RunSecretMasker : IRunSecretMasker
{
    private readonly string[] _secrets;
    private readonly (string Needle, string Replacement)[] _replacements;
    private readonly HashSet<string> _secretSet;
    private readonly bool _failedClosed;
    private readonly ILogger? _logger;

    /// <summary>A masker with nothing to mask: payloads pass through untouched.</summary>
    public static RunSecretMasker Inert { get; } = new(Array.Empty<string>(), failedClosed: false, null);

    /// <summary>A masker that withholds every non-empty payload.</summary>
    public static RunSecretMasker FailedClosed { get; } = new(Array.Empty<string>(), failedClosed: true, null);

    /// <summary>Creates a masker for the given secret values.</summary>
    /// <param name="secretValues">The plain secret strings; empty strings are ignored.</param>
    /// <param name="failedClosed">True to withhold everything instead of masking.</param>
    /// <param name="logger">Logs a warning (never a value) when masking throws; may be null.</param>
    public RunSecretMasker(IEnumerable<string> secretValues, bool failedClosed, ILogger? logger)
    {
        _failedClosed = failedClosed;
        _logger = logger;
        _secrets = secretValues.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToArray();
        _secretSet = new HashSet<string>(_secrets, StringComparer.Ordinal);

        // Every form a value can take in text: raw, as a JSON string body (quotes, backslashes, control characters
        // escaped), and as a URL component. Longest first, so a secret that contains another is replaced whole.
        var forms = new List<(string Needle, string Replacement)>();
        foreach (var secret in _secrets)
        {
            foreach (var form in new[] { secret, JsonEscaped(secret), Uri.EscapeDataString(secret) })
            {
                if (form.Length > 0 && !forms.Any(f => string.Equals(f.Needle, form, StringComparison.Ordinal)))
                {
                    forms.Add((form, IRunSecretMasker.Marker));
                }
            }
        }

        _replacements = forms.OrderByDescending(f => f.Needle.Length).ToArray();
    }

    /// <inheritdoc />
    public bool IsInert => !_failedClosed && _secrets.Length == 0;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Null or empty returns unchanged; an inert masker returns the text untouched (no re-serialisation).
    /// 2. A failed-closed masker returns null.
    /// 3. Otherwise rewrite the payload string by string (JSON-aware, recursing into JSON held in strings),
    ///    replacing each form of each secret, longest first, and any number whose text is a secret.
    /// 4. Any exception returns null and logs a warning without content.
    /// </remarks>
    public string? Mask(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return payload;
        }

        if (_failedClosed)
        {
            return null;
        }

        if (_secrets.Length == 0)
        {
            return payload;
        }

        try
        {
            return JsonStringRewriter.Rewrite(payload, ReplaceAll, number => _secretSet.Contains(number) ? IRunSecretMasker.Marker : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning("Secret masking failed ({ExceptionType}); the field is withheld from the response ({Length} characters).", ex.GetType().Name, payload.Length);
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Nothing to find without secrets or input. 2. Parse; the root must be an object with an object "properties".
    /// 3. A string property whose whole value equals a secret value is listed; a parse failure lists nothing
    ///    (the payload itself is still masked or withheld by Mask).
    /// </remarks>
    public IReadOnlyList<string> FindWithheldProperties(string? inputJson)
    {
        if (_secrets.Length == 0 || string.IsNullOrEmpty(inputJson))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(inputJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("properties", out var properties)
                || properties.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<string>();
            }

            var names = new List<string>();
            foreach (var property in properties.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String && _secretSet.Contains(property.Value.GetString() ?? string.Empty))
                {
                    names.Add(property.Name);
                }
            }

            return names;
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Replaces every form of every secret in a string.</summary>
    private string ReplaceAll(string text)
    {
        foreach (var (needle, replacement) in _replacements)
        {
            if (text.Contains(needle, StringComparison.Ordinal))
            {
                text = text.Replace(needle, replacement, StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>The body of the JSON string literal for <paramref name="value"/>, without the surrounding quotes.</summary>
    private static string JsonEscaped(string value)
    {
        var literal = JsonSerializer.Serialize(value);
        return literal[1..^1];
    }
}

/// <summary>The real <see cref="IRunSecretMaskerFactory"/>.</summary>
public sealed class RunSecretMaskerFactory : IRunSecretMaskerFactory
{
    private readonly ISecretAssetNameReader _nameReader;
    private readonly ILogger<RunSecretMaskerFactory> _logger;

    /// <summary>Creates the factory.</summary>
    /// <param name="nameReader">Looks up which names are currently secret (names only).</param>
    /// <param name="logger">Logs counts and failures, never values.</param>
    public RunSecretMaskerFactory(ISecretAssetNameReader nameReader, ILogger<RunSecretMaskerFactory> logger)
    {
        _nameReader = nameReader;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the recorded asset snapshot from the history. None: nothing to mask (an old run, or one with no assets).
    ///    Unreadable: fail closed.
    /// 2. Ask the reader which snapshot names are secret in the tenant now (skipped when the snapshot has no names);
    ///    a failure there fails closed.
    /// 3. Secret names = snapshot-secret names plus the currently-secret names (case-insensitive, the conservative
    ///    reading). For each, the value is the snapshot's Text value (a JSON string); a snapshot-secret entry whose
    ///    value is not a JSON string contributes its raw JSON text, so nothing marked secret is ever left unmasked.
    /// 4. Build the masker over those values.
    /// </remarks>
    public async Task<IRunSecretMasker> CreateAsync(string? historyJson, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var snapshot = RunHistoryParser.ExtractAssetSnapshot(historyJson);
        if (snapshot.Status == AssetSnapshotStatus.None)
        {
            return RunSecretMasker.Inert;
        }

        if (snapshot.Status == AssetSnapshotStatus.Unreadable)
        {
            _logger.LogWarning("A run's recorded asset lookup could not be read; its step payloads are withheld.");
            return RunSecretMasker.FailedClosed;
        }

        var withValue = snapshot.Entries.Where(e => !string.IsNullOrEmpty(e.ValueJson)).ToList();
        if (withValue.Count == 0)
        {
            return RunSecretMasker.Inert;
        }

        IReadOnlyCollection<string> currentlySecret;
        try
        {
            currentlySecret = await _nameReader.GetSecretNamesAsync(tenantId, withValue.Select(e => e.Name).Distinct(StringComparer.Ordinal).ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The current secret asset names could not be read ({ExceptionType}); step payloads are withheld.", ex.GetType().Name);
            return RunSecretMasker.FailedClosed;
        }

        var current = new HashSet<string>(currentlySecret, StringComparer.OrdinalIgnoreCase);
        var values = new List<string>();
        foreach (var entry in withValue.Where(e => e.IsSecret || current.Contains(e.Name)))
        {
            if (TextValueOf(entry) is { } value)
            {
                values.Add(value);
            }
        }

        _logger.LogInformation("Secret masking for a run: {SnapshotCount} bound asset(s), {SecretCount} secret.", withValue.Count, values.Count);
        return values.Count == 0 ? RunSecretMasker.Inert : new RunSecretMasker(values, failedClosed: false, _logger);
    }

    /// <summary>The Text value a snapshot entry holds: the decoded string when its value is a JSON string. A non-string value contributes
    /// its raw JSON text only when the run itself recorded it as secret; a name that is merely secret elsewhere in the tenant but held a
    /// number or object here contributes nothing (masking "5" everywhere would destroy the payload and protect nothing).</summary>
    private static string? TextValueOf(AssetSnapshotEntry entry)
    {
        try
        {
            using var document = JsonDocument.Parse(entry.ValueJson!);
            if (document.RootElement.ValueKind == JsonValueKind.String)
            {
                return document.RootElement.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
        }

        return entry.IsSecret ? entry.ValueJson : null;
    }
}
