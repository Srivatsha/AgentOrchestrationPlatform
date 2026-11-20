// File: AuditEventTypeCatalog.cs
// The per-event-type allow-list registry. An event may be written only when its EventType is registered here, its Category equals the registered
// one, every attribute NAME it carries is declared for that type, every value has the declared kind and fits the declared maximum length, and no
// string (attribute or typed column) is secret-shaped. Anything else is REFUSED at write time. A new component adds its event types by registering
// definitions (IAuditEventTypeProvider in its own composition, or AuditEventTypeCatalog.Register) - the catalog is open for registration and closed
// for anything unregistered.
//
// The catalog also produces the canonical attributes JSON (sorted keys, guids in lower-case D form, invariant numbers) that the hash chain covers.
// Each attribute can be flagged Loggable: only loggable attribute values are copied into the per-record structured log line a SIEM collects.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.Audit.Domain;

/// <summary>The kinds of attribute value an event type may declare.</summary>
public enum AuditAttributeKind
{
    /// <summary>Text up to a declared maximum length.</summary>
    String = 0,

    /// <summary>A 32-bit integer.</summary>
    Int = 1,

    /// <summary>A boolean.</summary>
    Bool = 2,

    /// <summary>A GUID.</summary>
    Guid = 3,

    /// <summary>A SHA-256 digest as 64 lower-case hex characters (a digest is not a secret, so it is exempt from the long-hex-run guard).</summary>
    HashHex = 4,
}

/// <summary>One permitted attribute of an event type.</summary>
/// <param name="Name">The attribute name (letters, digits, dot, underscore; at most 60 characters).</param>
/// <param name="Kind">The value kind.</param>
/// <param name="MaxLength">The maximum length for a string value (ignored for other kinds).</param>
/// <param name="Loggable">True when the value may appear in the structured log line.</param>
public sealed record AuditAttributeSpec(string Name, AuditAttributeKind Kind, int MaxLength = 0, bool Loggable = false)
{
    /// <summary>Declares a string attribute.</summary>
    /// <param name="name">The name.</param>
    /// <param name="maxLength">The maximum length.</param>
    /// <param name="loggable">Whether the value may be logged.</param>
    /// <returns>The spec.</returns>
    public static AuditAttributeSpec Text(string name, int maxLength, bool loggable = false) => new(name, AuditAttributeKind.String, maxLength, loggable);

    /// <summary>Declares an integer attribute.</summary>
    /// <param name="name">The name.</param>
    /// <param name="loggable">Whether the value may be logged.</param>
    /// <returns>The spec.</returns>
    public static AuditAttributeSpec Integer(string name, bool loggable = false) => new(name, AuditAttributeKind.Int, 0, loggable);

    /// <summary>Declares a boolean attribute.</summary>
    /// <param name="name">The name.</param>
    /// <param name="loggable">Whether the value may be logged.</param>
    /// <returns>The spec.</returns>
    public static AuditAttributeSpec Flag(string name, bool loggable = false) => new(name, AuditAttributeKind.Bool, 0, loggable);

    /// <summary>Declares a GUID attribute.</summary>
    /// <param name="name">The name.</param>
    /// <param name="loggable">Whether the value may be logged.</param>
    /// <returns>The spec.</returns>
    public static AuditAttributeSpec Identifier(string name, bool loggable = false) => new(name, AuditAttributeKind.Guid, 0, loggable);

    /// <summary>Declares a SHA-256 digest attribute (64 hex characters).</summary>
    /// <param name="name">The name.</param>
    /// <param name="loggable">Whether the value may be logged.</param>
    /// <returns>The spec.</returns>
    public static AuditAttributeSpec Digest(string name, bool loggable = false) => new(name, AuditAttributeKind.HashHex, 0, loggable);
}

/// <summary>The registration of one event type.</summary>
/// <param name="EventType">The event type name (for example <c>broker.lease.granted</c>).</param>
/// <param name="Category">The category every event of this type must carry.</param>
/// <param name="Attributes">The permitted attributes.</param>
public sealed record AuditEventTypeDefinition(string EventType, string Category, IReadOnlyList<AuditAttributeSpec> Attributes)
{
    /// <summary>Creates a definition from a params list.</summary>
    /// <param name="eventType">The event type.</param>
    /// <param name="category">The category.</param>
    /// <param name="attributes">The permitted attributes.</param>
    /// <returns>The definition.</returns>
    public static AuditEventTypeDefinition Of(string eventType, string category, params AuditAttributeSpec[] attributes) => new(eventType, category, attributes);
}

/// <summary>Supplies event type definitions to the catalog; a component implements this in its own composition and registers it in DI.</summary>
public interface IAuditEventTypeProvider
{
    /// <summary>Gets the definitions this component contributes.</summary>
    IEnumerable<AuditEventTypeDefinition> Definitions { get; }
}

/// <summary>The result of validating an event against the catalog.</summary>
/// <param name="AttributesJson">The canonical attributes JSON.</param>
/// <param name="Loggable">The attribute values the structured log may carry, keyed by name.</param>
public sealed record AuditValidated(string AttributesJson, IReadOnlyDictionary<string, object> Loggable);

/// <summary>The allow-list registry of event types, attributes and kinds.</summary>
public sealed class AuditEventTypeCatalog
{
    private readonly ConcurrentDictionary<string, AuditEventTypeDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly AuditSecretGuard _guard;

    /// <summary>Creates a catalog.</summary>
    /// <param name="guard">The secret guard applied to every string (the default one when null).</param>
    public AuditEventTypeCatalog(AuditSecretGuard? guard = null)
    {
        _guard = guard ?? AuditSecretGuard.Default;
    }

    /// <summary>Gets every registered definition.</summary>
    public IReadOnlyCollection<AuditEventTypeDefinition> All => _definitions.Values.ToArray();

    /// <summary>Gets the secret guard this catalog applies.</summary>
    public AuditSecretGuard Guard => _guard;

    /// <summary>The coalescing count a summary row carries; allowed on every event type (an integer).</summary>
    public const string SuppressedCountAttribute = "suppressedCount";

    /// <summary>The implicit declaration of <see cref="SuppressedCountAttribute"/> for types that do not declare it.</summary>
    private static readonly AuditAttributeSpec ImplicitSuppressedCount = AuditAttributeSpec.Integer(SuppressedCountAttribute, loggable: true);

    /// <summary>Registers a definition.</summary>
    /// <param name="definition">The definition.</param>
    /// <exception cref="ArgumentException">The name is malformed, an attribute name repeats or is malformed, or the same event type is already registered with a different shape.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Check the event type and category are lower-case dotted/dashed names, and every attribute name is a plain identifier without duplicates.
    /// 2. Re-registering an identical definition is a no-op (two hosts composing the same component); a different one under the same name is refused.
    /// </remarks>
    public void Register(AuditEventTypeDefinition definition)
    {
        ValidateName(definition.EventType, "event type");
        ValidateName(definition.Category, "category");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in definition.Attributes)
        {
            if (!IsPlainName(attribute.Name) || attribute.Name.Length > 60 || !seen.Add(attribute.Name))
            {
                throw new ArgumentException($"Attribute name '{attribute.Name}' of event type '{definition.EventType}' is malformed or repeated.");
            }

            if (attribute.Kind == AuditAttributeKind.String && attribute.MaxLength is <= 0 or > 2000)
            {
                throw new ArgumentException($"String attribute '{attribute.Name}' of '{definition.EventType}' needs a MaxLength between 1 and 2000.");
            }
        }

        var existing = _definitions.GetOrAdd(definition.EventType, definition);
        if (!ReferenceEquals(existing, definition) && !SameShape(existing, definition))
        {
            throw new ArgumentException($"Event type '{definition.EventType}' is already registered with a different shape.");
        }
    }

    /// <summary>Registers every definition of a provider.</summary>
    /// <param name="provider">The provider.</param>
    public void Register(IAuditEventTypeProvider provider)
    {
        foreach (var definition in provider.Definitions)
        {
            Register(definition);
        }
    }

    /// <summary>Finds a definition.</summary>
    /// <param name="eventType">The event type.</param>
    /// <returns>The definition, or null when unregistered.</returns>
    public AuditEventTypeDefinition? Find(string eventType) => _definitions.TryGetValue(eventType, out var d) ? d : null;

    /// <summary>Validates an event against its registration and the secret guard.</summary>
    /// <param name="auditEvent">The event.</param>
    /// <returns>The canonical attributes JSON and the loggable values.</returns>
    /// <exception cref="AuditWriteException">The event is refused (<see cref="AuditWriteFailure.Refused"/>); the message names the event type and attribute NAMES, never a value.</exception>
    /// <remarks>
    /// Steps:
    /// 1. The event type must be registered and the category must equal the registered one.
    /// 2. Every attribute name must be declared (the integer coalescing count "suppressedCount" is implicitly allowed on every type); a null value is
    ///    skipped; every other value must have the declared kind and fit the maximum length.
    /// 3. Every string (attribute values and the typed text columns of the event) must pass the secret guard.
    /// 4. Write the canonical JSON with keys in ordinal order.
    /// </remarks>
    public AuditValidated Validate(AuditEvent auditEvent)
    {
        var definition = Find(auditEvent.EventType)
            ?? throw Refused($"Unknown audit event type '{Safe(auditEvent.EventType)}'.");
        if (!string.Equals(definition.Category, auditEvent.Category, StringComparison.Ordinal))
        {
            throw Refused($"Event type '{definition.EventType}' belongs to category '{definition.Category}', not the category supplied.");
        }

        foreach (var (column, text) in TypedTextColumns(auditEvent))
        {
            if (_guard.FindMatch(text) is { } match)
            {
                throw Refused($"Column '{column}' of event type '{definition.EventType}' looks like a secret ({match}).");
            }
        }

        var specs = definition.Attributes.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var normalized = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var loggable = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, raw) in auditEvent.Attributes)
        {
            if (!specs.TryGetValue(name, out var spec))
            {
                // The coalescing count is allowed on every event type (build-platform-audit PA-F01): any record of an anonymous caller can be coalesced,
                // and its summary row carries how many occurrences the window folded in. It is an integer, never text.
                if (!string.Equals(name, SuppressedCountAttribute, StringComparison.Ordinal))
                {
                    throw Refused($"Attribute '{Safe(name)}' is not allowed for event type '{definition.EventType}'.");
                }

                spec = ImplicitSuppressedCount;
            }

            if (raw is null)
            {
                continue;
            }

            var value = Normalize(definition, spec, raw);
            normalized[name] = value;
            if (spec.Loggable)
            {
                loggable[name] = value;
            }
        }

        return new AuditValidated(ToCanonicalJson(normalized), loggable);
    }

    /// <summary>Converts a raw attribute value to its declared kind or refuses it.</summary>
    /// <param name="definition">The event type.</param>
    /// <param name="spec">The attribute's declaration.</param>
    /// <param name="raw">The raw value.</param>
    /// <returns>The normalized value (string, int, bool or lower-case guid text).</returns>
    private object Normalize(AuditEventTypeDefinition definition, AuditAttributeSpec spec, object raw)
    {
        switch (spec.Kind)
        {
            case AuditAttributeKind.String:
                if (raw is not string text)
                {
                    throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' must be a string.");
                }

                if (text.Length > spec.MaxLength)
                {
                    throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' is longer than {spec.MaxLength} characters.");
                }

                if (_guard.FindMatch(text) is { } match)
                {
                    throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' looks like a secret ({match}).");
                }

                return text;
            case AuditAttributeKind.Int:
                if (raw is int i)
                {
                    return i;
                }

                if (raw is long l && l is >= int.MinValue and <= int.MaxValue)
                {
                    return (int)l;
                }

                throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' must be an integer.");
            case AuditAttributeKind.Bool:
                return raw is bool b ? b : throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' must be a boolean.");
            case AuditAttributeKind.HashHex:
                if (raw is string hex && hex.Length == 64 && hex.All(Uri.IsHexDigit))
                {
                    return hex.ToLowerInvariant();
                }

                throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' must be a SHA-256 digest in hex.");
            default:
                if (raw is Guid g)
                {
                    return g.ToString("D", CultureInfo.InvariantCulture);
                }

                if (raw is string s && Guid.TryParse(s, out var parsed))
                {
                    return parsed.ToString("D", CultureInfo.InvariantCulture);
                }

                throw Refused($"Attribute '{spec.Name}' of '{definition.EventType}' must be a GUID.");
        }
    }

    /// <summary>Lists the typed text columns of an event that the guard must test.</summary>
    /// <param name="e">The event.</param>
    /// <returns>Column name and text pairs.</returns>
    private static IEnumerable<(string Column, string? Text)> TypedTextColumns(AuditEvent e)
    {
        yield return (nameof(e.ReasonCode), e.ReasonCode);
        yield return (nameof(e.NodeId), e.NodeId);
        yield return (nameof(e.TargetSystem), e.TargetSystem);
        yield return (nameof(e.TargetType), e.TargetType);
        yield return (nameof(e.ScopeName), e.ScopeName);
        yield return (nameof(e.Role), e.Role);
        yield return (nameof(e.VaultProvider), e.VaultProvider);
    }

    /// <summary>Writes the canonical JSON object.</summary>
    /// <param name="values">The sorted, normalized values.</param>
    /// <returns>The JSON text, "{}" when empty.</returns>
    private static string ToCanonicalJson(SortedDictionary<string, object> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in values)
            {
                switch (value)
                {
                    case string s:
                        writer.WriteString(name, s);
                        break;
                    case int i:
                        writer.WriteNumber(name, i);
                        break;
                    case bool b:
                        writer.WriteBoolean(name, b);
                        break;
                    default:
                        writer.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture));
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static AuditWriteException Refused(string message) => new(AuditWriteFailure.Refused, message);

    /// <summary>Shortens a caller-supplied NAME for an error message and strips anything but plain characters.</summary>
    /// <param name="name">The name.</param>
    /// <returns>At most 60 plain characters.</returns>
    private static string Safe(string? name) =>
        new((name ?? string.Empty).Take(60).Select(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '?').ToArray());

    private static bool SameShape(AuditEventTypeDefinition a, AuditEventTypeDefinition b) =>
        a.Category == b.Category && a.Attributes.SequenceEqual(b.Attributes);

    private static void ValidateName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || !name.All(c => (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9') || c is '.' or '-'))
        {
            throw new ArgumentException($"The {what} '{Safe(name)}' must be lower-case letters, digits, dots and dashes (at most 100 characters).");
        }
    }

    private static bool IsPlainName(string name) =>
        !string.IsNullOrEmpty(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_');
}
