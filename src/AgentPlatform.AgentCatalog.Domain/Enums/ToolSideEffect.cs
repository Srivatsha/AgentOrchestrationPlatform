// File: ToolSideEffect.cs
// Whether a tool only reads or can change something outside the platform (spec section 21). A
// Write tool makes publishing its agent version subject to maker-checker.

using System.Text.Json.Serialization;

namespace AgentPlatform.AgentCatalog.Domain.Enums;

/// <summary>The declared side effect of a tool version.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ToolSideEffect
{
    /// <summary>Only reads data.</summary>
    ReadOnly = 0,

    /// <summary>Changes state somewhere (sends, writes, deletes).</summary>
    Write = 1,
}
