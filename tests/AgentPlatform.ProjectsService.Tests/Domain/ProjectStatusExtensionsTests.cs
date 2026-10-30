// File: ProjectStatusExtensionsTests.cs
// Proves the ProjectStatus <-> ref.ProjectStatusCodes.StatusId round-trip this chunk's persistence
// layer depends on, and that an unrecognized code fails loudly rather than silently defaulting.

namespace AgentPlatform.ProjectsService.Tests.Domain;

using AgentPlatform.ProjectsService.Domain.Enums;

using Xunit;

/// <summary>Proves the <see cref="ProjectStatus"/> &lt;-&gt; <c>ref.ProjectStatusCodes.StatusId</c> round-trip this chunk's persistence layer depends on.</summary>
public sealed class ProjectStatusExtensionsTests
{
    /// <summary>Every known <see cref="ProjectStatus"/> converts to its documented StatusId and back to the identical status.</summary>
    /// <param name="status">The status under test.</param>
    /// <param name="expectedId">Its documented <c>ref.ProjectStatusCodes.StatusId</c>.</param>
    [Theory]
    [InlineData(ProjectStatus.Active, (byte)1)]
    [InlineData(ProjectStatus.Archived, (byte)2)]
    public void ToStatusId_And_ParseStatusId_RoundTrip(ProjectStatus status, byte expectedId)
    {
        var statusId = status.ToStatusId();

        Assert.Equal(expectedId, statusId);
        Assert.Equal(status, ProjectStatusExtensions.ParseStatusId(statusId));
    }

    /// <summary>An unrecognized StatusId fails loudly with ArgumentOutOfRangeException rather than silently defaulting to some status.</summary>
    [Fact]
    public void ParseStatusId_UnrecognizedValue_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProjectStatusExtensions.ParseStatusId(99));
    }
}
