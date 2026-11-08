// File: AssetAlreadyExistsException.cs
// Added 2026-11-07 (build-console-module-fixes, G11). Thrown by a create-only asset write when a row
// already exists at the same (tenant, project, name). The Gateway maps it to HTTP 409. Raised from the
// UQ_Assets_Tenant_Project_Name violation, so the decision is atomic and never races a prior read.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when a create-only asset write finds the name already used at that scope.</summary>
public sealed class AssetAlreadyExistsException : Exception
{
    /// <summary>Creates the exception for the colliding name and scope.</summary>
    /// <param name="name">The asset name that already exists.</param>
    /// <param name="projectId">The project scope, or null for the tenant default.</param>
    public AssetAlreadyExistsException(string name, Guid? projectId)
        : base(projectId.HasValue
            ? $"An asset named '{name}' already exists in this project."
            : $"An asset named '{name}' already exists at the tenant level.")
    {
    }
}
