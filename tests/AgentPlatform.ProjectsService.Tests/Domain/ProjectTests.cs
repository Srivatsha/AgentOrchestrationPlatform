// File: ProjectTests.cs
// Pure unit tests for the Project aggregate's own invariants and state transition, in isolation
// from EF Core - mirroring build-approvals-hitl's ApprovalTaskTests.cs precedent.

namespace AgentPlatform.ProjectsService.Tests.Domain;

using AgentPlatform.ProjectsService.Domain.Entities;
using AgentPlatform.ProjectsService.Domain.Enums;

using Xunit;

/// <summary>Pure unit tests for the <see cref="Project"/> aggregate's own invariants and state transition.</summary>
public sealed class ProjectTests
{
    /// <summary>Valid inputs produce a brand-new, Active project with a freshly generated identity and every field echoed back.</summary>
    [Fact]
    public void Create_ValidInputs_ProducesActiveProjectWithFreshIdentity()
    {
        var tenantId = Guid.NewGuid();
        var createdBy = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var project = Project.Create(tenantId, "Invoice Automation", "Processes vendor invoices", createdBy, now);

        Assert.NotEqual(Guid.Empty, project.ProjectId.Value);
        Assert.Equal(tenantId, project.TenantId);
        Assert.Equal("Invoice Automation", project.Name);
        Assert.Equal("Processes vendor invoices", project.Description);
        Assert.Equal(ProjectStatus.Active, project.Status);
        Assert.Equal(createdBy, project.CreatedBy);
        Assert.Equal(now, project.CreatedAt);
    }

    /// <summary>A null description is a valid, accepted input - description is genuinely optional.</summary>
    [Fact]
    public void Create_NullDescription_IsAccepted()
    {
        var project = Project.Create(Guid.NewGuid(), "No Description Project", null, Guid.NewGuid(), DateTimeOffset.UtcNow);

        Assert.Null(project.Description);
    }

    /// <summary>An empty, whitespace-only, or null name is rejected - a project must have a non-blank name.</summary>
    /// <param name="blankName">The invalid name under test.</param>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Create_BlankName_Throws(string? blankName)
    {
        Assert.Throws<ArgumentException>(() => Project.Create(Guid.NewGuid(), blankName!, null, Guid.NewGuid(), DateTimeOffset.UtcNow));
    }

    /// <summary>A project must belong to a real tenant - Guid.Empty is rejected.</summary>
    [Fact]
    public void Create_EmptyTenantId_Throws()
    {
        Assert.Throws<ArgumentException>(() => Project.Create(Guid.Empty, "Name", null, Guid.NewGuid(), DateTimeOffset.UtcNow));
    }

    /// <summary>A project must record a real creating user - Guid.Empty is rejected.</summary>
    [Fact]
    public void Create_EmptyCreatedBy_Throws()
    {
        Assert.Throws<ArgumentException>(() => Project.Create(Guid.NewGuid(), "Name", null, Guid.Empty, DateTimeOffset.UtcNow));
    }

    /// <summary>MarkArchived applies the in-memory Active -> Archived transition - see Project.cs's header for why this is never the mechanism the real transition depends on.</summary>
    [Fact]
    public void MarkArchived_TransitionsFromActiveToArchived()
    {
        var project = Project.Create(Guid.NewGuid(), "Name", null, Guid.NewGuid(), DateTimeOffset.UtcNow);

        project.MarkArchived();

        Assert.Equal(ProjectStatus.Archived, project.Status);
    }
}
