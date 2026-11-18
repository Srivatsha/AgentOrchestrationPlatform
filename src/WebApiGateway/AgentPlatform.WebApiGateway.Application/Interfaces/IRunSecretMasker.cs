// File: IRunSecretMasker.cs
// build-asset-secrets: the ports behind masking secret asset values out of run payloads before they
// leave the Gateway.
//   IRunSecretMasker         one run's masking decision: replaces every occurrence of the run's secret asset
//                            values in a payload with a fixed marker. Fail closed.
//   IRunSecretMaskerFactory  builds that masker from the run's engine history (which records the asset
//                            snapshot the run started with) and the tenant.
//   ISecretAssetNameReader   which of some asset names are CURRENTLY flagged secret in the tenant - names
//                            only, never values - so a run that started before the flag was set is masked too.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Masks the secret asset values of one run out of payload text.</summary>
public interface IRunSecretMasker
{
    /// <summary>The fixed text that replaces a secret value.</summary>
    public const string Marker = "[secret withheld]";

    /// <summary>True when there is nothing to mask and nothing went wrong; <see cref="Mask"/> then returns its input unchanged.</summary>
    bool IsInert { get; }

    /// <summary>
    /// Replaces every occurrence of every secret value in <paramref name="payload"/> (raw, JSON-escaped and
    /// URL-escaped forms, and occurrences inside JSON held in strings) with <see cref="Marker"/>.
    /// </summary>
    /// <param name="payload">A payload or message, or null.</param>
    /// <returns>The masked text; null (withhold) when masking could not be completed, never the raw value. Null or empty input is returned unchanged.</returns>
    string? Mask(string? payload);

    /// <summary>
    /// Names the top-level properties of a step input (<c>{"properties":{...},...}</c>) whose entire value is a secret value.
    /// </summary>
    /// <param name="inputJson">The step input JSON, or null.</param>
    /// <returns>The property names, in order of appearance; empty when none or when the input is not that shape.</returns>
    IReadOnlyList<string> FindWithheldProperties(string? inputJson);
}

/// <summary>Builds the <see cref="IRunSecretMasker"/> for one run.</summary>
public interface IRunSecretMaskerFactory
{
    /// <summary>Builds the masker from the run's history and tenant.</summary>
    /// <param name="historyJson">The raw engine history JSON, or null when there is none.</param>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A masker; when the recorded asset snapshot exists but cannot be read, or the lookup fails, one that withholds every non-empty payload (fail closed).</returns>
    Task<IRunSecretMasker> CreateAsync(string? historyJson, TenantId tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Reads which asset names are currently secret in a tenant. Names only; the value is never selected.</summary>
public interface ISecretAssetNameReader
{
    /// <summary>Returns those of <paramref name="names"/> for which any asset row in the tenant (any project scope) is flagged secret.</summary>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="names">Candidate asset names (the run's snapshot names).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyCollection<string>> GetSecretNamesAsync(TenantId tenantId, IReadOnlyCollection<string> names, CancellationToken cancellationToken = default);
}
