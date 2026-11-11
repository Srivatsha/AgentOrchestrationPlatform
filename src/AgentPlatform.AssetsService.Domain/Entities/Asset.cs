// File: Asset.cs
// Domain read-model for one assets.Assets row. This is the one place
// component-technical-specification.md §17's LSP rule - "every typed getter throws the same
// AssetTypeMismatchException shape when the stored type doesn't match what was asked for" - is
// expressed and unit-testable in isolation from EF Core, mirroring build-projects-service's
// Project.cs precedent of keeping a core business rule in one Domain-level place rather than
// re-derived per caller (this chunk's own Deliverables: "project-level-overrides-tenant-level
// lookup order is implemented once, inside IAssetReader" - the type-check analog of that same
// discipline lives here).
//
// WRITE-SIDE NOTE: this type is deliberately read-oriented. IAssetWriter's Upsert* methods never
// construct an Asset - AssetWriterService passes primitive values straight to IAssetStore, and
// EfAssetStore manages AssetId/CreatedAt/UpdatedAt bookkeeping directly against its own
// AssetRecord persistence shape (Infrastructure's job, per the Project structure convention).
// Asset exists to give every READ path (IAssetReader's four typed getters plus
// GetCredentialAsync) one shared, validated shape to dispatch from - constructed by
// EfAssetStore.FindAsync when mapping a row back from the database.

namespace AgentPlatform.AssetsService.Domain.Entities;

using AgentPlatform.AssetsService.Domain.Enums;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>
/// One <c>assets.Assets</c> row, reconstructed from persistence. Exactly one of the five value
/// slots (<c>TextValue</c>/<c>IntegerValue</c>/<c>BoolValue</c>/<c>JsonValue</c>/the
/// <c>(CredentialTargetType, CredentialScopeName)</c> pair) is populated, matching <see cref="Type"/> -
/// enforced by this constructor, never left to caller discipline alone.
/// </summary>
public sealed class Asset
{
    /// <summary>This asset's identity.</summary>
    public AssetId AssetId { get; }

    /// <summary>The owning tenant. A raw <see cref="Guid"/>, not
    /// <c>AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId</c> - Domain carries zero
    /// ProjectReferences, per the Project structure convention.</summary>
    public Guid TenantId { get; }

    /// <summary>The owning project, or <see langword="null"/> for a tenant-level default.</summary>
    public Guid? ProjectId { get; }

    /// <summary>The asset's name. Unique per (TenantId, ProjectId, Name) -
    /// <c>UQ_Assets_Tenant_Project_Name</c>.</summary>
    public string Name { get; }

    /// <summary>The stored type - which single value slot below is actually populated.</summary>
    public AssetType Type { get; }

    /// <summary>When this row was first created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>When this row was last written.</summary>
    public DateTimeOffset UpdatedAt { get; }

    /// <summary>True for a secret Text asset (build-asset-secrets): its value is write-only and every
    /// management read withholds it. Always false for any other type.</summary>
    public bool IsSecret { get; }

    private readonly string? _textValue;
    private readonly long? _integerValue;
    private readonly bool? _boolValue;
    private readonly string? _jsonValue;
    private readonly string? _credentialTargetType;
    private readonly string? _credentialScopeName;

    /// <summary>
    /// Reconstructs an <see cref="Asset"/> from already-persisted state. Validates that exactly
    /// the value slot(s) matching <paramref name="type"/> are populated and every other slot is
    /// <see langword="null"/> - a malformed row (e.g. from a future bad migration or a direct SQL
    /// edit) fails loudly here rather than being silently misread by a typed getter.
    /// </summary>
    /// <param name="assetId">This asset's identity.</param>
    /// <param name="tenantId">The owning tenant; must not be <see cref="Guid.Empty"/>.</param>
    /// <param name="projectId">The owning project, or <see langword="null"/> for a tenant-level default.</param>
    /// <param name="name">The asset's name; must not be null/blank.</param>
    /// <param name="type">The stored type.</param>
    /// <param name="textValue">Populated iff <paramref name="type"/> is <see cref="AssetType.Text"/>.</param>
    /// <param name="integerValue">Populated iff <paramref name="type"/> is <see cref="AssetType.Integer"/>.</param>
    /// <param name="boolValue">Populated iff <paramref name="type"/> is <see cref="AssetType.Bool"/>.</param>
    /// <param name="jsonValue">Populated (as raw JSON text) iff <paramref name="type"/> is <see cref="AssetType.Json"/>.</param>
    /// <param name="credentialTargetType">Populated together with <paramref name="credentialScopeName"/> iff <paramref name="type"/> is <see cref="AssetType.Credential"/>.</param>
    /// <param name="credentialScopeName">Populated together with <paramref name="credentialTargetType"/> iff <paramref name="type"/> is <see cref="AssetType.Credential"/>.</param>
    /// <param name="createdAt">Creation timestamp.</param>
    /// <param name="updatedAt">Last-write timestamp.</param>
    /// <param name="isSecret">True for a secret Text asset; a secret asset of any other type is rejected.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="tenantId"/> is
    /// <see cref="Guid.Empty"/>, <paramref name="name"/> is null/blank, or the populated value
    /// slot(s) do not match <paramref name="type"/> exactly.</exception>
    public Asset(
        AssetId assetId,
        Guid tenantId,
        Guid? projectId,
        string name,
        AssetType type,
        string? textValue,
        long? integerValue,
        bool? boolValue,
        string? jsonValue,
        string? credentialTargetType,
        string? credentialScopeName,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        bool isSecret = false)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("An asset must belong to a real tenant.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("An asset must have a non-blank name.", nameof(name));
        }

        ValidateShape(type, textValue, integerValue, boolValue, jsonValue, credentialTargetType, credentialScopeName);

        if (isSecret && type != AssetType.Text)
        {
            throw new ArgumentException("Only a Text asset can be secret.", nameof(isSecret));
        }

        AssetId = assetId;
        TenantId = tenantId;
        ProjectId = projectId;
        Name = name;
        Type = type;
        _textValue = textValue;
        _integerValue = integerValue;
        _boolValue = boolValue;
        _jsonValue = jsonValue;
        _credentialTargetType = credentialTargetType;
        _credentialScopeName = credentialScopeName;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        IsSecret = isSecret;
    }

    /// <summary>Returns the stored text value.</summary>
    /// <exception cref="AssetTypeMismatchException">Thrown when <see cref="Type"/> is not <see cref="AssetType.Text"/>.</exception>
    public string AsText() => Type == AssetType.Text
        ? _textValue!
        : throw new AssetTypeMismatchException(Name, Type, AssetType.Text);

    /// <summary>Returns the stored integer value.</summary>
    /// <exception cref="AssetTypeMismatchException">Thrown when <see cref="Type"/> is not <see cref="AssetType.Integer"/>.</exception>
    public long AsInteger() => Type == AssetType.Integer
        ? _integerValue!.Value
        : throw new AssetTypeMismatchException(Name, Type, AssetType.Integer);

    /// <summary>Returns the stored boolean value.</summary>
    /// <exception cref="AssetTypeMismatchException">Thrown when <see cref="Type"/> is not <see cref="AssetType.Bool"/>.</exception>
    public bool AsBool() => Type == AssetType.Bool
        ? _boolValue!.Value
        : throw new AssetTypeMismatchException(Name, Type, AssetType.Bool);

    /// <summary>Returns the stored JSON value as raw text (parsed into a <c>JsonDocument</c> at the Application/Infrastructure boundary, never inside Domain).</summary>
    /// <exception cref="AssetTypeMismatchException">Thrown when <see cref="Type"/> is not <see cref="AssetType.Json"/>.</exception>
    public string AsJson() => Type == AssetType.Json
        ? _jsonValue!
        : throw new AssetTypeMismatchException(Name, Type, AssetType.Json);

    /// <summary>
    /// Builds a <see cref="CredentialScope"/> from this asset's stored
    /// <c>(CredentialTargetType, CredentialScopeName)</c> pair - never a secret value, per this
    /// chunk's Do-not list. The returned scope is handed, unmodified, to
    /// <c>ICredentialBrokerClient.RequestAsync</c> - this method performs no authorization check
    /// of its own; see component-technical-specification.md §17's 2026-10-02 correction for why
    /// none exists to perform here.
    /// </summary>
    /// <exception cref="AssetTypeMismatchException">Thrown when <see cref="Type"/> is not <see cref="AssetType.Credential"/>.</exception>
    public CredentialScope AsCredentialScope() => Type == AssetType.Credential
        ? new CredentialScope(_credentialTargetType!, _credentialScopeName!)
        : throw new AssetTypeMismatchException(Name, Type, AssetType.Credential);

    /// <summary>
    /// Enforces that exactly the value slot(s) matching <paramref name="type"/> are populated and
    /// every other slot is <see langword="null"/>.
    /// </summary>
    private static void ValidateShape(
        AssetType type,
        string? textValue,
        long? integerValue,
        bool? boolValue,
        string? jsonValue,
        string? credentialTargetType,
        string? credentialScopeName)
    {
        var populatedCount = new[]
        {
            textValue is not null,
            integerValue is not null,
            boolValue is not null,
            jsonValue is not null,
            credentialTargetType is not null || credentialScopeName is not null,
        }.Count(populated => populated);

        if (populatedCount != 1)
        {
            throw new ArgumentException(
                $"An asset row must populate exactly one value slot; found {populatedCount}.",
                nameof(type));
        }

        var shapeIsValid = type switch
        {
            AssetType.Text => textValue is not null,
            AssetType.Integer => integerValue is not null,
            AssetType.Bool => boolValue is not null,
            AssetType.Json => jsonValue is not null,
            AssetType.Credential => !string.IsNullOrWhiteSpace(credentialTargetType) && !string.IsNullOrWhiteSpace(credentialScopeName),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unrecognized AssetType."),
        };

        if (!shapeIsValid)
        {
            throw new ArgumentException($"The populated value slot does not match AssetType '{type}'.", nameof(type));
        }
    }
}
