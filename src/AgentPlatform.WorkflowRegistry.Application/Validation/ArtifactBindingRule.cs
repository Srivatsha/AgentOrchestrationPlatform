// File: ArtifactBindingRule.cs
// The rule for the artifactRef input binding (build-connector-framework D9, C44). A node property whose whole value is the JSON object
// {"artifactRef":"<artifact id or a binding that resolves to one>"} asks the Runner to hand the node a stored result artifact. That is allowed ONLY
// for node types whose descriptor says acceptsArtifactRef, because the content is resolved inside the consuming node's activity and no other node type
// knows how to receive it: any other node type is refused with ARTIFACT_BINDING_NOT_SUPPORTED, at draft save (this rule runs in the structural
// validator) and again at promotion (PromotionGraphValidator). The set of accepting types below must equal the Runner's node type descriptors
// (a test in the Runner suite proves it), so the Registry needs no reference to the Runner.

using System.Text.Json;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Detects artifactRef bindings and says which node types accept them.</summary>
public static class ArtifactBindingRule
{
    /// <summary>The stable code a refusal carries.</summary>
    public const string NotSupportedCode = "ARTIFACT_BINDING_NOT_SUPPORTED";

    /// <summary>Node types that accept an artifactRef binding (equal to the descriptors' acceptsArtifactRef).</summary>
    public static readonly IReadOnlySet<string> AcceptingNodeTypes = new HashSet<string>(StringComparer.Ordinal) { "agent.invoke" };

    /// <summary>True when the whole value is a JSON object with exactly one member, "artifactRef", whose value is a string.</summary>
    /// <param name="value">A node property value.</param>
    /// <returns>True for an artifactRef binding.</returns>
    public static bool IsArtifactRef(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 || value.TrimStart()[0] != '{')
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 4 });
            var members = document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.EnumerateObject().ToList() : null;
            return members is { Count: 1 } && members[0].NameEquals("artifactRef") && members[0].Value.ValueKind == JsonValueKind.String;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The property keys of a node that hold an artifactRef binding although the node type does not accept one.</summary>
    /// <param name="nodeType">The node type.</param>
    /// <param name="properties">The node's properties.</param>
    /// <returns>The offending property keys (empty when fine).</returns>
    public static IReadOnlyList<string> Refused(string nodeType, IReadOnlyDictionary<string, string> properties) =>
        AcceptingNodeTypes.Contains(nodeType)
            ? Array.Empty<string>()
            : properties.Where(p => IsArtifactRef(p.Value)).Select(p => p.Key).ToList();
}
