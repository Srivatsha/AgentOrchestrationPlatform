// File: IntakeCleanup.cs
// Leaves no Running test intake behind: when the intake test collections finish, every intake of a tenant seeded by these tests (name "EmailIntakeTests ...") is set to
// Stopped, so a Runner or Platform API host that later runs against the same test database (EmailIntake:Enabled in Development) never polls or dispatches them.

using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Stops the test intakes at the end of a collection.</summary>
public sealed class IntakeCleanup : IAsyncLifetime
{
    /// <inheritdoc/>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc/>
    public Task DisposeAsync() => IntakeHarness.ExecAsync(@"
UPDATE i SET Status = N'Stopped', PausedReason = NULL
FROM intake.Intakes i JOIN tenancy.Tenants t ON t.TenantId = i.TenantId
WHERE t.Name LIKE N'EmailIntakeTests %' AND i.Status <> N'Stopped';");
}
