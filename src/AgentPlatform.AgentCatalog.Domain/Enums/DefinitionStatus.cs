// File: DefinitionStatus.cs
// The two lifecycle states of an agent version or a tool version (spec section 21 schema):
// a Draft is editable; a Published version is immutable for good (service rule and SQL trigger).

using System.Text.Json.Serialization;

namespace AgentPlatform.AgentCatalog.Domain.Enums;

/// <summary>Lifecycle state of an agent version or tool version.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DefinitionStatus
{
    /// <summary>Editable. At most one draft exists per agent and per tool.</summary>
    Draft = 0,

    /// <summary>Immutable. Workflows pin to a published version.</summary>
    Published = 1,
}
