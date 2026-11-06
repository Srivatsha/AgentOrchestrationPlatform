// File: AssetProjectNotFoundException.cs
// Thrown by every AssetWriterService write when the supplied ProjectId does not resolve to a
// project in the caller's own tenant (component-technical-specification.md §15's DIP rule). A
// genuinely missing id and another tenant's id raise this same exception with the same fixed
// message, which carries no id, so the two are indistinguishable to the caller.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when an asset write's <c>ProjectId</c> is not a project visible to the caller's tenant.</summary>
public sealed class AssetProjectNotFoundException : Exception
{
    /// <summary>Creates the exception. The message is fixed and deliberately omits the id.</summary>
    public AssetProjectNotFoundException()
        : base("The specified project was not found.")
    {
    }
}
