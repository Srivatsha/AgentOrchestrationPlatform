// File: LeasedSecret.cs
// The credential value a Credential Broker lease delivered (build-connector-credentials part 2): a flat map of named string fields (for example
// {"apiKey": "..."} or {"username": "...", "password": "..."}). It is held in memory for the duration of ONE connector call and never anywhere else.
//
// It is a sealed CLASS, never a record: a record would print its members. The values are reachable only through Reveal(); ToString(), the debugger
// display and every JSON serializer produce a fixed redacted marker, so an accidental log line, interpolation, exception message or serialization of a
// lease (or of anything holding one) shows no value, no field name and no field count.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentPlatform.AgentRuntime.Application.Models;

/// <summary>An immutable set of named secret string fields with a redacted <see cref="ToString"/> and a redacting JSON converter.</summary>
[DebuggerDisplay("LeasedSecret [redacted]")]
[JsonConverter(typeof(LeasedSecretRedactingConverter))]
public sealed class LeasedSecret
{
    /// <summary>The marker every text form prints.</summary>
    public const string RedactedMarker = "[redacted secret fields]";

    private readonly Dictionary<string, string> _fields;

    /// <summary>Creates the holder; the dictionary is copied.</summary>
    /// <param name="fields">The named values, compared case-sensitively.</param>
    public LeasedSecret(IReadOnlyDictionary<string, string> fields)
    {
        _fields = new Dictionary<string, string>(fields, StringComparer.Ordinal);
    }

    /// <summary>Returns a copy of the fields. The caller must not log, persist or serialize it.</summary>
    /// <returns>A new dictionary.</returns>
    public Dictionary<string, string> Reveal() => new(_fields, StringComparer.Ordinal);

    /// <summary>Returns a fixed redacted marker, never a name or a value.</summary>
    /// <returns>The marker text.</returns>
    public override string ToString() => RedactedMarker;
}

/// <summary>Serializes a <see cref="LeasedSecret"/> as the redacted marker and refuses to read one: a secret never travels through a serializer by accident.</summary>
public sealed class LeasedSecretRedactingConverter : JsonConverter<LeasedSecret>
{
    /// <inheritdoc/>
    public override LeasedSecret? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("A leased secret is never read from JSON.");

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, LeasedSecret value, JsonSerializerOptions options) =>
        writer.WriteStringValue(LeasedSecret.RedactedMarker);
}
