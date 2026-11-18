// File: AssetType.cs
// In-process mirror of ref.AssetTypeCodes (data-model-specification.md §4.1: "Text", "Integer",
// "Bool", "Json", "Credential" - AssetTypeId 1-5 respectively, seeded by
// 0015_Assets_SchemaAndTables.sql). A categorical value backed by a real ref.* table, never a bare
// string/enum invented ad hoc - the numeric codes here exist purely to round-trip the TINYINT
// column efficiently; ref.AssetTypeCodes remains the single source of truth for the
// code/description pairing. Mirrors build-projects-service's ProjectStatus.cs precedent exactly.

namespace AgentPlatform.AssetsService.Domain.Enums;

/// <summary>
/// The type of a named asset value. <see cref="Credential"/> is the one pointer-only type: its
/// row carries no secret, only a <c>(TargetType, ScopeName)</c> pair resolved through the
/// Credential Broker - see <c>Asset.AsCredentialScope</c>.
/// </summary>
public enum AssetType : byte
{
    /// <summary>A plain string value.</summary>
    Text = 1,

    /// <summary>A 64-bit integer value.</summary>
    Integer = 2,

    /// <summary>A boolean value.</summary>
    Bool = 3,

    /// <summary>An arbitrary JSON document value.</summary>
    Json = 4,

    /// <summary>A pointer only - <c>(CredentialTargetType, CredentialScopeName)</c> - never a
    /// secret value itself. See component-technical-specification.md §17's Responsibility section.</summary>
    Credential = 5,
}

/// <summary>Conversions between <see cref="AssetType"/> and <c>ref.AssetTypeCodes.AssetTypeId</c>.</summary>
public static class AssetTypeExtensions
{
    /// <summary>Returns the <c>ref.AssetTypeCodes.AssetTypeId</c> this type round-trips to.</summary>
    /// <param name="type">The type to convert.</param>
    public static byte ToTypeId(this AssetType type) => (byte)type;

    /// <summary>
    /// Parses a <c>ref.AssetTypeCodes.AssetTypeId</c> value read back from the database into its
    /// <see cref="AssetType"/>.
    /// </summary>
    /// <param name="typeId">The raw TINYINT value read from <c>assets.Assets.AssetTypeId</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown for any value not seeded in
    /// <c>ref.AssetTypeCodes</c> - this would mean the application and schema have drifted out of
    /// sync, which must fail loudly rather than silently default.</exception>
    public static AssetType ParseTypeId(byte typeId) => typeId switch
    {
        1 => AssetType.Text,
        2 => AssetType.Integer,
        3 => AssetType.Bool,
        4 => AssetType.Json,
        5 => AssetType.Credential,
        _ => throw new ArgumentOutOfRangeException(nameof(typeId), typeId, "Unrecognized ref.AssetTypeCodes.AssetTypeId."),
    };
}
