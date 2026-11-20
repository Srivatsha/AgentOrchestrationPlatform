// File: IntakeCleanup.cs
// Leaves no Running test intake and no deliverable test message behind: when the intake test collections finish, every intake of a tenant seeded by these tests (name
// "EmailIntakeTests ...") is set to Stopped and every message of those tenants still Stored is moved to Failed TEST_CLEANUP (QA-B1), so a Runner or Platform API host
// that later runs against the same test database (EmailIntake:Enabled in Development) never polls or dispatches them. StopAllAsync is also called by the tests that
// need an outbox holding only their own rows.

using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Stops the test intakes and clears their outbox at the end of a collection.</summary>
public sealed class IntakeCleanup : IAsyncLifetime
{
    /// <summary>The reason code the cleanup gives the Stored messages it clears.</summary>
    public const string CleanupReason = "TEST_CLEANUP";

    /// <inheritdoc/>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc/>
    public Task DisposeAsync() => StopAllAsync();

    /// <summary>Stops every test intake and fails every Stored message of the test tenants.</summary>
    /// <returns>A task.</returns>
    public static Task StopAllAsync() => IntakeHarness.ExecAsync(@"
UPDATE i SET Status = N'Stopped', PausedReason = NULL
FROM intake.Intakes i JOIN tenancy.Tenants t ON t.TenantId = i.TenantId
WHERE t.Name LIKE N'EmailIntakeTests %' AND i.Status <> N'Stopped';
UPDATE m SET State = N'Failed', ReasonCode = N'" + CleanupReason + @"'
FROM intake.Messages m JOIN tenancy.Tenants t ON t.TenantId = m.TenantId
WHERE t.Name LIKE N'EmailIntakeTests %' AND m.State = N'Stored';");
}
