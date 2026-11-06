// File: FakeProjectValidator.cs
// Configurable IProjectValidator test double for the pure unit tests. The real tenant-filtered
// IProjectReader behaviour is proven end to end in the Gateway integration tests
// (TenantGuardsIntegrationTests), which run the real EfProjectReader through the real adapter;
// this fake only lets the unit tests prove ordering (permission first) and that the store is
// never reached when the project is refused.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;

public sealed class FakeProjectValidator : IProjectValidator
{
    /// <summary>The answer returned for every project id.</summary>
    public bool Exists { get; set; } = true;

    /// <summary>Every project id that was checked, in order.</summary>
    public List<Guid> Checked { get; } = new();

    public Task<bool> ProjectExistsAsync(Guid projectId)
    {
        Checked.Add(projectId);
        return Task.FromResult(Exists);
    }
}
