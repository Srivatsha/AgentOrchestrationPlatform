// File: IProjectValidator.cs
// LOCAL PORT (added 2026-11-06, build-tenant-guards) through which this service asks "is this
// ProjectId a real project in the caller's own tenant?" before it persists the id. Same
// deliberate seam style as this project's local IPermissionChecker.cs: ProjectsService.Application
// owns the real IProjectReader (component-technical-specification.md §15), but this Application
// project takes no ProjectReference on it, so the port is declared locally and the Gateway
// composition root (WebApiGateway.Infrastructure/DependencyInjection/ProjectValidatorAdapters.cs)
// bridges it to the real IProjectReader.FindAsync. No concrete implementation ships from here.

namespace AgentPlatform.AssetsService.Application.Interfaces;

/// <summary>Validates that a project id belongs to the caller's own tenant. See this file's header
/// for why this is a local port rather than a reference to the Projects service.</summary>
public interface IProjectValidator
{
    /// <summary>Reports whether the project is visible to the caller's ambient tenant.</summary>
    /// <param name="projectId">The project id to check.</param>
    /// <returns>True when the project exists in the caller's tenant (archived projects included);
    /// false when it does not exist OR belongs to another tenant - the two are indistinguishable
    /// by design, so a foreign id can never be used to probe existence.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the project through the real project reader, which is tenant-filtered.
    /// 2. Return true iff a project came back; never throws for an unknown id.
    /// </remarks>
    Task<bool> ProjectExistsAsync(Guid projectId);
}
