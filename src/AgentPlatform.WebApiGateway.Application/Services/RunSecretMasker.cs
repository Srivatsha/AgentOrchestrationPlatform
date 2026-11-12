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
// Fail closed everywhere: an unreadable snapshot, a failed name lookup, a secret value too short to mask by
// character (under MinimumSecretLength, which the Assets write path also enforces), or an exception while
// masking makes the masker withhold (return null for) every non-empty payload. No log line carries a value
// or a payload; only counts and the exception type.
//
// Matching: every form of a value (raw, the .NET and relaxed/Newtonsoft JSON escapings, each with and
// without the "\/" slash escape, percent-encoded, the JavaScript encodeURIComponent percent form that leaves !'()* bare, the
// Python quote percent form that leaves "/" bare, and each percent form with "+" for a space) is matched
// case-insensitively, the raw form included (so a lower and an upper case hex escape, "%2f" and "%2F" are one; matching
// the raw value case-insensitively over-masks, which errs safe). All matches over the ORIGINAL text are
// collected, overlapping and adjacent ranges merged, and each merged range replaced once, so overlapping
// secrets cannot leave a fragment and a marker is never searched again. Out of scope by design: Base64 and any other
// transform of a value (hashing, HTML entities, reversing, splitting across fields); only the textual escapings above are matched.

using System.Text.Encodings.Web;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IRunSecretMasker"/>: masks a fixed set of secret values, or withholds everything when it is a failed-closed instance.</summary>
public sealed class RunSecretMasker : IRunSecretMasker
{
    /// <summary>The shortest secret value that is masked by character; a shorter non-empty one withholds the whole payload instead.</summary>
    public const int MinimumSecretLength = 8;

    /// <summary>A slash as some serializers write it: backslash then slash.</summary>
    private const string SlashEscape = @"\/";

    private readonly string[] _secrets;
    private readonly string[] _needles;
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
        _logger = logger;
        _secrets = secretValues.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToArray();
        _secretSet = new HashSet<string>(_secrets, StringComparer.Ordinal);

        // A value too short to mask by character (it would shred every payload and protect little) withholds the payload.
        _failedClosed = failedClosed || _secrets.Any(v => v.Length < MinimumSecretLength);

        // Every form a value can take in text, matched case-insensitively (see the header).
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var secret in _secrets)
        {
            var standard = JsonEscaped(secret, JavaScriptEncoder.Default);
            var relaxed = JsonEscaped(secret, JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
            var percent = Uri.EscapeDataString(secret);
            var percentForms = new[]
            {
                percent,
                // JavaScript encodeURIComponent leaves !'()* unescaped.
                percent.Replace("%21", "!", StringComparison.OrdinalIgnoreCase).Replace("%27", "'", StringComparison.OrdinalIgnoreCase)
                    .Replace("%28", "(", StringComparison.OrdinalIgnoreCase).Replace("%29", ")", StringComparison.OrdinalIgnoreCase)
                    .Replace("%2A", "*", StringComparison.OrdinalIgnoreCase),
                // Python urllib.parse.quote (default safe characters) also leaves "/" unescaped.
                percent.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase),
            };
            var variants = new List<string>
            {
                secret, standard, relaxed, standard.Replace("/", SlashEscape, StringComparison.Ordinal), relaxed.Replace("/", SlashEscape, StringComparison.Ordinal),
                secret.Replace("/", SlashEscape, StringComparison.Ordinal),
            };
            foreach (var form in percentForms)
            {
                variants.Add(form);
                variants.Add(form.Replace("%20", "+", StringComparison.Ordinal));
            }

            foreach (var form in variants)
            {
                if (form.Length > 0)
                {
                    forms.Add(form);
                }
            }
        }

        _needles = forms.ToArray();
    }

    /// <inheritdoc />
    public bool IsInert => !_failedClosed && _secrets.Length == 0;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Null or empty returns unchanged; an inert masker returns the text untouched (no re-serialisation).
    /// 2. A failed-closed masker returns null.
    /// 3. Otherwise rewrite the payload string by string (JSON-aware, recursing into JSON held in strings),
    ///    replacing every match of every form of every secret in one pass (see ReplaceAll), and any number whose text is a secret.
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
                    names.Add(ReplaceAll(property.Name));
                }
            }

            return names;
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Replaces every form of every secret in a string, in one pass over the original text.</summary>
    /// <param name="text">The string.</param>
    /// <remarks>
    /// Steps:
    /// 1. Find every match of every needle (case-insensitive) in the ORIGINAL text, as [start, end) ranges.
    /// 2. Sort by start and merge ranges that overlap or touch.
    /// 3. Copy the text between ranges and write one marker per merged range. The marker is never searched.
    /// </remarks>
    private string ReplaceAll(string text)
    {
        List<(int Start, int End)>? ranges = null;
        foreach (var needle in _needles)
        {
            var from = 0;
            while (from <= text.Length - needle.Length)
            {
                var at = text.IndexOf(needle, from, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    break;
                }

                (ranges ??= new List<(int, int)>()).Add((at, at + needle.Length));
                from = at + 1;
            }
        }

        if (ranges is null)
        {
            return text;
        }

        ranges.Sort((x, y) => x.Start != y.Start ? x.Start.CompareTo(y.Start) : y.End.CompareTo(x.End));
        var result = new System.Text.StringBuilder(text.Length);
        var copied = 0;
        var (currentStart, currentEnd) = ranges[0];
        for (var i = 1; i <= ranges.Count; i++)
        {
            if (i < ranges.Count && ranges[i].Start <= currentEnd)
            {
                currentEnd = Math.Max(currentEnd, ranges[i].End);
                continue;
            }

            result.Append(text, copied, currentStart - copied).Append(IRunSecretMasker.Marker);
            copied = currentEnd;
            if (i < ranges.Count)
            {
                (currentStart, currentEnd) = ranges[i];
            }
        }

        result.Append(text, copied, text.Length - copied);
        return result.ToString();
    }

    /// <summary>The body of the JSON string literal for <paramref name="value"/>, without the surrounding quotes.</summary>
    /// <param name="value">The value.</param>
    /// <param name="encoder">Which escaping rules to apply.</param>
    private static string JsonEscaped(string value, JavaScriptEncoder encoder)
    {
        var literal = JsonSerializer.Serialize(value, new JsonSerializerOptions { Encoder = encoder });
        return literal[1..^1];
    }
}

/// <summary>The real <see cref="IRunSecretMaskerFactory"/>.</summary>
public sealed class RunSecretMaskerFactory : IRunSecretMaskerFactory
{
    /// <summary>The deepest chain of sub-workflows whose asset snapshots are merged; deeper fails closed.</summary>
    public const int MaxChildDepth = 5;

    /// <summary>The most child histories read for one run (the Runner caps a run at 100 sub-workflow calls); more fails closed.</summary>
    public const int MaxChildHistories = 100;

    /// <summary>The most distinct histories one factory instance (one request) remembers; a request touches one or two.</summary>
    private const int MaxCachedMaskers = 16;

    private readonly ISecretAssetNameReader _nameReader;
    private readonly IRunTraceSource _traceSource;
    private readonly ILogger<RunSecretMaskerFactory> _logger;
    private readonly Dictionary<string, Task<IRunSecretMasker>> _cache = new(StringComparer.Ordinal);
    private readonly object _cacheLock = new();

    /// <summary>Creates the factory.</summary>
    /// <param name="nameReader">Looks up which names are currently secret (names only).</param>
    /// <param name="traceSource">Reads sub-workflow children's histories, which hold their own asset snapshots.</param>
    /// <param name="logger">Logs counts and failures, never values.</param>
    public RunSecretMaskerFactory(ISecretAssetNameReader nameReader, IRunTraceSource traceSource, ILogger<RunSecretMaskerFactory> logger)
    {
        _nameReader = nameReader;
        _traceSource = traceSource;
        _logger = logger;
    }

    /// <summary>
    /// Returns the masker for a history, building it once per factory instance. The factory is registered scoped, so one
    /// instance serves one request: the run reader and the timeline service (or step details) in the same request share one
    /// history read, child walk and name lookup instead of each doing their own. The key is the tenant plus a SHA-256 of the
    /// history text, so a history that changed between two reads gets its own masker; nothing outlives the request.
    /// </summary>
    /// <param name="historyJson">The raw engine history JSON, or null.</param>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Key = tenant id + hash of the history text (null history hashes as empty).
    /// 2. A remembered task for the key is awaited and returned; otherwise build one (BuildAsync) and remember it.
    /// 3. A build that was cancelled or threw is forgotten so the next call retries; the cache holds at most MaxCachedMaskers entries.
    /// </remarks>
    public async Task<IRunSecretMasker> CreateAsync(string? historyJson, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var key = tenantId.Value.ToString("N") + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(historyJson ?? string.Empty)));
        Task<IRunSecretMasker> build;
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(key, out build!))
            {
                if (_cache.Count >= MaxCachedMaskers)
                {
                    _cache.Clear();
                }

                build = BuildAsync(historyJson, tenantId, cancellationToken);
                _cache[key] = build;
            }
        }

        try
        {
            return await build.ConfigureAwait(false);
        }
        catch
        {
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(key, out var current) && ReferenceEquals(current, build))
                {
                    _cache.Remove(key);
                }
            }

            throw;
        }
    }

    /// <summary>Builds the masker for a history (uncached).</summary>
    /// <param name="historyJson">The raw engine history JSON, or null.</param>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read the recorded asset snapshot from the history and from every sub-workflow child's history (see CollectEntriesAsync),
    ///    merged. None everywhere: nothing to mask (an old run, or one with no assets). Unreadable anywhere, or a child that cannot
    ///    be read, too deep or too many: fail closed.
    /// 2. Ask the reader which snapshot names are secret in the tenant now (skipped when the snapshot has no names);
    ///    a failure there fails closed.
    /// 3. Secret names = snapshot-secret names plus the currently-secret names (case-insensitive, the conservative
    ///    reading). For each, the value is the snapshot's Text value (a JSON string); a snapshot-secret entry whose
    ///    value is not a JSON string contributes its raw JSON text, so nothing marked secret is ever left unmasked.
    /// 4. Build the masker over those values; it withholds everything when any value is shorter than the minimum length.
    /// </remarks>
    private async Task<IRunSecretMasker> BuildAsync(string? historyJson, TenantId tenantId, CancellationToken cancellationToken)
    {
        var collected = await CollectEntriesAsync(historyJson, cancellationToken).ConfigureAwait(false);
        if (collected is null)
        {
            return RunSecretMasker.FailedClosed;
        }

        var withValue = collected.Where(e => !string.IsNullOrEmpty(e.ValueJson)).ToList();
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

    /// <summary>Collects the asset snapshot entries of a run and of all its sub-workflow descendants.</summary>
    /// <param name="historyJson">The run's own history.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The merged entries (possibly empty); null when anything could not be read (the caller fails closed).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Work breadth first from the run's own history: read its snapshot (Unreadable returns null) and whether it started children.
    /// 2. A history with children must name its own instance id (ExecutionStarted); the children are then listed from the engine's
    ///    Instances table by parent id (the history records a started child with an empty id, so it cannot be used). A listing failure
    ///    returns null. An instance not yet created (a child just scheduled) is simply not listed: it has recorded nothing yet.
    /// 3. A child id must start with the parent's instance id and a colon (the engine's naming, and a guard against reading an
    ///    unrelated instance). Otherwise null.
    /// 4. More than MaxChildDepth levels, or more than MaxChildHistories children in all, returns null.
    /// 5. Read each child's history by instance id; a failure returns null (never a log line with content). An empty history is
    ///    skipped. A history whose own ExecutionStarted instance id is not the id requested returns null (hardening).
    /// </remarks>
    private async Task<List<AssetSnapshotEntry>?> CollectEntriesAsync(string? historyJson, CancellationToken cancellationToken)
    {
        var entries = new List<AssetSnapshotEntry>();
        var queue = new Queue<(string? History, int Depth)>();
        queue.Enqueue((historyJson, 0));
        var childrenRead = 0;
        while (queue.Count > 0)
        {
            var (history, depth) = queue.Dequeue();
            var snapshot = RunHistoryParser.ExtractAssetSnapshot(history);
            if (snapshot.Status == AssetSnapshotStatus.Unreadable)
            {
                _logger.LogWarning("A run's recorded asset lookup could not be read; its step payloads are withheld.");
                return null;
            }

            entries.AddRange(snapshot.Entries);

            var links = RunHistoryParser.ExtractChildInstances(history);
            if (!links.HasChildren)
            {
                continue;
            }

            if (string.IsNullOrEmpty(links.InstanceId))
            {
                _logger.LogWarning("A run's sub-workflow children could not be identified; its step payloads are withheld.");
                return null;
            }

            if (depth + 1 > MaxChildDepth)
            {
                _logger.LogWarning("A run's sub-workflow tree exceeds the supported depth ({Depth}); its step payloads are withheld.", depth + 1);
                return null;
            }

            IReadOnlyList<string> childIds;
            try
            {
                childIds = await _traceSource.GetChildInstanceIdsAsync(links.InstanceId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("A run's sub-workflow instances could not be listed ({ExceptionType}); step payloads are withheld.", ex.GetType().Name);
                return null;
            }

            if (childIds.Any(id => string.IsNullOrEmpty(id) || !id.StartsWith(links.InstanceId + ":", StringComparison.Ordinal)))
            {
                _logger.LogWarning("A run's sub-workflow children could not be identified; its step payloads are withheld.");
                return null;
            }

            if (childrenRead + childIds.Count > MaxChildHistories)
            {
                _logger.LogWarning("A run's sub-workflow tree exceeds the supported size ({Count} children); its step payloads are withheld.", childrenRead + childIds.Count);
                return null;
            }

            foreach (var childId in childIds)
            {
                childrenRead++;
                try
                {
                    var trace = await _traceSource.GetInstanceTraceAsync(childId, cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(trace.HistoryJson))
                    {
                        continue;
                    }

                    if (!string.Equals(RunHistoryParser.ExtractChildInstances(trace.HistoryJson).InstanceId, childId, StringComparison.Ordinal))
                    {
                        _logger.LogWarning("A sub-workflow history did not belong to the instance requested; step payloads are withheld.");
                        return null;
                    }

                    queue.Enqueue((trace.HistoryJson, depth + 1));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning("A sub-workflow history could not be read ({ExceptionType}); step payloads are withheld.", ex.GetType().Name);
                    return null;
                }
            }
        }

        return entries;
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
