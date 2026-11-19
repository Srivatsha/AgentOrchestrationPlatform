// File: ConnectorCredential.cs
// The credential of ONE connector call, ready to put on the wire (build-connector-credentials part 2): the manifest's auth placement joined to the values of the
// lease secret's named fields. It is created by ConnectorCredential.Create (the HTTP engine's placement rules, see AuthPlacements for the contract table),
// handed to the HTTP engine inside the request, applied to the outgoing message at send time and then dropped. It lives in memory for the one call.
//
// It is a sealed CLASS, never a record: ToString(), the debugger display and every JSON serializer give a fixed redacted marker, so the request description
// (HttpEngineRequest, a record that prints its members) can hold one without ever printing a value. The request URL the engine is given never contains the
// credential: a query-placed key is added to the message URI at send time, so the URL used for origin checks, paging and logs is the credential-free one.
//
// ScrubValues lists every exact value (and the encoded forms a server might echo: JSON-escaped, URL-escaped, the Basic header's base64) of length six or more,
// for SecretScrubber to remove from step output, error text and anything logged.

// The Application layer holds no HTTP types (an architecture test keeps System.Net.Http out of it): the Toolkit's Infrastructure puts the header forms on the
// message (CredentialWire) from Reveal(); the query form is plain URI work and lives here.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>How a credential reaches the wire.</summary>
public enum CredentialKind
{
    /// <summary>A named request header.</summary>
    Header,

    /// <summary>A named query parameter.</summary>
    Query,

    /// <summary>The Authorization header, Basic.</summary>
    Basic,

    /// <summary>The Authorization header, Bearer.</summary>
    Bearer,
}

/// <summary>The outcome of building a credential: the credential, "no credential needed", or a fixed failure code.</summary>
/// <param name="Credential">The credential, or null when none is needed or building failed.</param>
/// <param name="FailureCode">PLACEMENT_NOT_SUPPORTED or SECRET_FIELD_MISSING when building failed, else null.</param>
public sealed record ConnectorCredentialResult(ConnectorCredential? Credential, string? FailureCode)
{
    /// <summary>Code: the engine does not support the manifest's auth placement or type.</summary>
    public const string PlacementNotSupported = "PLACEMENT_NOT_SUPPORTED";

    /// <summary>Code: the leased secret does not hold the fields the placement reads.</summary>
    public const string SecretFieldMissing = "SECRET_FIELD_MISSING";

    /// <summary>True when building did not fail (the credential may still be null for auth type none).</summary>
    public bool IsOk => FailureCode is null;
}

/// <summary>A leased credential bound to a wire placement, with a redacted text and JSON form.</summary>
[DebuggerDisplay("ConnectorCredential [redacted]")]
[JsonConverter(typeof(ConnectorCredentialRedactingConverter))]
public sealed class ConnectorCredential
{
    /// <summary>The marker every text form prints.</summary>
    public const string RedactedMarker = "[redacted credential]";

    private const int MinimumScrubLength = 6;

    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string? _name;
    private readonly string _first;
    private readonly string? _second;

    private ConnectorCredential(CredentialKind kind, string? name, string first, string? second)
    {
        Kind = kind;
        _name = name;
        _first = first;
        _second = second;
    }

    /// <summary>Gets how the credential reaches the wire.</summary>
    public CredentialKind Kind { get; }

    /// <summary>Gets the header or query parameter name (apiKey placements), or null.</summary>
    public string? Name => _name;

    /// <summary>
    /// Builds the credential the HTTP engine delivers for a manifest's auth block and a leased secret's fields.
    /// </summary>
    /// <param name="auth">The manifest's auth block.</param>
    /// <param name="fields">The lease secret's named fields (revealed for this call; the caller never logs them).</param>
    /// <returns>The credential, "none needed" (a null credential and no failure), or a failure code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. type none: nothing to deliver.
    /// 2. type databaseLogin and oauth2ClientCredentials: refused with PLACEMENT_NOT_SUPPORTED (this engine has no such placement).
    /// 3. apiKey: the placement must be header or query with a name; read apiKey (or value). bearer: token (or value). basic: username and password.
    /// 4. A missing or empty field is SECRET_FIELD_MISSING (the field names are never put in the result).
    /// </remarks>
    public static ConnectorCredentialResult Create(ManifestAuth auth, IReadOnlyDictionary<string, string> fields)
    {
        switch (auth.Type)
        {
            case "none":
                return new ConnectorCredentialResult(null, null);
            case "apiKey":
                if (auth.PlacementName is not { Length: > 0 } name || auth.PlacementIn is not (AuthPlacements.Header or AuthPlacements.Query))
                {
                    return new ConnectorCredentialResult(null, ConnectorCredentialResult.PlacementNotSupported);
                }

                var key = First(fields, AuthPlacements.ApiKeyField, AuthPlacements.ValueField);
                return key is null
                    ? new ConnectorCredentialResult(null, ConnectorCredentialResult.SecretFieldMissing)
                    : new ConnectorCredentialResult(new ConnectorCredential(auth.PlacementIn == AuthPlacements.Header ? CredentialKind.Header : CredentialKind.Query, name, key, null), null);
            case "bearer":
                var token = First(fields, AuthPlacements.TokenField, AuthPlacements.ValueField);
                return token is null
                    ? new ConnectorCredentialResult(null, ConnectorCredentialResult.SecretFieldMissing)
                    : new ConnectorCredentialResult(new ConnectorCredential(CredentialKind.Bearer, null, token, null), null);
            case "basic":
                var user = First(fields, AuthPlacements.UsernameField);
                var password = First(fields, AuthPlacements.PasswordField);
                return user is null || password is null || user.Contains(':', StringComparison.Ordinal)
                    ? new ConnectorCredentialResult(null, ConnectorCredentialResult.SecretFieldMissing)
                    : new ConnectorCredentialResult(new ConnectorCredential(CredentialKind.Basic, null, user, password), null);
            default:
                // databaseLogin, oauth2ClientCredentials and anything else: no placement of this engine carries it.
                return new ConnectorCredentialResult(null, ConnectorCredentialResult.PlacementNotSupported);
        }
    }

    /// <summary>Tells whether the HTTP engine has a placement for the manifest's auth block (so a lease is worth requesting).</summary>
    /// <param name="auth">The manifest's auth block.</param>
    /// <returns>True for none, apiKey with a header or query placement and a name, bearer and basic; false for databaseLogin, oauth2ClientCredentials and anything else.</returns>
    public static bool IsSupported(ManifestAuth auth) => auth.Type switch
    {
        "none" or "bearer" or "basic" => true,
        "apiKey" => auth.PlacementName is { Length: > 0 } && auth.PlacementIn is AuthPlacements.Header or AuthPlacements.Query,
        _ => false,
    };

    /// <summary>Returns the material the wire placement needs: the apiKey or token (or the user name for Basic) and, for Basic, the password.</summary>
    /// <returns>The values. The caller (the Toolkit's wire code) must not log, persist or serialize them.</returns>
    public (string First, string? Second) Reveal() => (_first, _second);

    /// <summary>Returns the URL to send: for a query placement the credential parameter is added (any same-named parameter already there is dropped); otherwise the URL unchanged.</summary>
    /// <param name="uri">The credential-free URL the engine checked.</param>
    /// <returns>The URL to put on the message. Never logged.</returns>
    public Uri ApplyToUri(Uri uri)
    {
        if (Kind != CredentialKind.Query)
        {
            return uri;
        }

        var builder = new UriBuilder(uri);
        var kept = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair => !string.Equals(Uri.UnescapeDataString(pair.Split('=', 2)[0]), _name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        kept.Add(Uri.EscapeDataString(_name!) + "=" + Uri.EscapeDataString(_first));
        builder.Query = string.Join('&', kept);
        return builder.Uri;
    }

    /// <summary>Lists every exact value to scrub from output, errors and logs: each secret value of at least six characters and the encoded forms a server may echo.</summary>
    /// <returns>The values, longest first so a long value is removed before a shorter one inside it.</returns>
    public IReadOnlyList<string> ScrubValues()
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in new[] { _first, _second })
        {
            if (value is { Length: >= MinimumScrubLength })
            {
                values.Add(value);
                values.Add(JsonSerializer.Serialize(value).Trim('"'));                  // the default encoder: " for a quote, + for a plus
                values.Add(JsonSerializer.Serialize(value, RelaxedJson).Trim('"'));      // the relaxed encoder: \" for a quote
                values.Add(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal));
                values.Add(Uri.EscapeDataString(value));
            }
        }

        if (Kind == CredentialKind.Basic)
        {
            // A server that reflects the Authorization header echoes the Base64 of "user:password"; the pair is long even when each part is short.
            values.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(_first + ":" + _second)));
        }

        return values.OrderByDescending(v => v.Length).ToList();
    }

    /// <summary>Returns a fixed redacted marker, never a name or a value.</summary>
    /// <returns>The marker text.</returns>
    public override string ToString() => RedactedMarker;

    private static string? First(IReadOnlyDictionary<string, string> fields, params string[] names)
    {
        foreach (var name in names)
        {
            if (fields.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }
}

/// <summary>Serializes a <see cref="ConnectorCredential"/> as its redacted marker and refuses to read one.</summary>
public sealed class ConnectorCredentialRedactingConverter : JsonConverter<ConnectorCredential>
{
    /// <inheritdoc/>
    public override ConnectorCredential? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("A connector credential is never read from JSON.");

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, ConnectorCredential value, JsonSerializerOptions options) =>
        writer.WriteStringValue(ConnectorCredential.RedactedMarker);
}

/// <summary>Removes exact secret values from text and JSON records before they can reach step output, an error, an artifact or a log line.</summary>
public static class SecretScrubber
{
    /// <summary>The text that replaces every removed value.</summary>
    public const string Replacement = "[redacted]";

    /// <summary>Replaces every occurrence of every value in a text.</summary>
    /// <param name="text">The text (may be null).</param>
    /// <param name="values">The values to remove (see <see cref="ConnectorCredential.ScrubValues"/>).</param>
    /// <returns>The scrubbed text; the same instance when nothing matched.</returns>
    public static string? Scrub(string? text, IReadOnlyList<string> values)
    {
        if (string.IsNullOrEmpty(text) || values.Count == 0)
        {
            return text;
        }

        var result = text;
        foreach (var value in values)
        {
            if (value.Length > 0)
            {
                result = result.Replace(value, Replacement, StringComparison.Ordinal);
            }
        }

        return result;
    }

    /// <summary>Scrubs one JSON record: when its text holds any value the record is rewritten with the values removed (and still valid JSON); otherwise it is returned as is.</summary>
    /// <param name="record">The record.</param>
    /// <param name="values">The values to remove.</param>
    /// <returns>The record, scrubbed when needed.</returns>
    public static JsonElement ScrubRecord(JsonElement record, IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return record;
        }

        var raw = record.GetRawText();
        var scrubbed = Scrub(raw, values)!;
        if (ReferenceEquals(raw, scrubbed) || string.Equals(raw, scrubbed, StringComparison.Ordinal))
        {
            return record;
        }

        try
        {
            using var document = JsonDocument.Parse(scrubbed);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Removing a value broke the JSON (a value spanned a structural character): drop the record's content rather than keep any of it.
            using var document = JsonDocument.Parse("{\"redacted\":true}");
            return document.RootElement.Clone();
        }
    }
}
