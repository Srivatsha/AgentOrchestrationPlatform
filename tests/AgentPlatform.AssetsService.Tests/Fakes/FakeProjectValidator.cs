// File: FakeProjectValidator.cs
// Configurable IProjectValidator test double for the pure unit tests. The real tenant-filtered
// IProjectReader behaviour is proven end to end in the Gateway integration tests
// (TenantGuardsIntegrationTests), which run the real EfProjectReader through the real adapter;
// this fake only lets the unit tests prove ordering (permission first) and that the store is
// never reached when the project is refused.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;

/// <summary>
/// Configurable <see cref="IProjectValidator"/> test double: answers every project id with the
/// <see cref="Exists"/> flag and records each id it was asked about, so unit tests can assert both
/// that a refused project stops the write and that the validator was (or was not) consulted at all.
/// </summary>
public sealed class FakeProjectValidator : IProjectValidator
{
    /// <summary>The answer returned for every project id.</summary>
    public bool Exists { get; set; } = true;

    /// <summary>Every project id that was checked, in order.</summary>
    public List<Guid> Checked { get; } = new();

    /// <summary>
    /// Records <paramref name="projectId"/> in <see cref="Checked"/> and returns the configured
    /// <see cref="Exists"/> value without any tenant or database lookup.
    /// </summary>
    /// <param name="projectId">The project id the service under test asked about.</param>
    /// <returns>The current value of <see cref="Exists"/>.</returns>
    public Task<bool> ProjectExistsAsync(Guid projectId)
    {
        Checked.Add(projectId);
        return Task.FromResult(Exists);
    }
}
