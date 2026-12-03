// File: LockedTenantPurge.cs
// Removes the e-mail intake and message, workflow, run, approval, relational job, project connection link and asset rows a test left in a LOCKED fixed tenant (Test Settings or Test Isolation), so the tenant is empty again for the next
// holder (queue step 16, owner 2026-11-29). FixedTestData.LockAsync resets a tenant's projects, memberships, quotas, settings and persona grants, but not these rows
// (an immutable published version cannot be deleted by anybody, so the lock cannot promise to remove everything); a test that holds the lock and creates drafts, runs
// and approval tasks calls PurgeAsync at the end (and at the start, to clear what a crashed holder left). Each statement runs on its own and a refusal (a guard
// trigger, an immutable version) is traced as a warning, never thrown, so the test's own result is not hidden. It only ever receives the id of a tenant the caller
// holds the lock for; it never touches a tenant a test does not own exclusively. Shared by every test project that links it (like TestDatabase.cs); it needs only
// Microsoft.Data.SqlClient and TestDatabase.cs.

using Microsoft.Data.SqlClient;

/// <summary>Deletes workflow, run, approval and asset rows of a tenant the caller holds the fixed-test-data lock for.</summary>
internal static class LockedTenantPurge
{
    private static readonly string[] Statements =
    {
        "DELETE FROM observability.CostLedger WHERE TenantId = @T;",
        "DELETE FROM intake.Messages WHERE TenantId = @T;",
        "DELETE FROM intake.Intakes WHERE TenantId = @T;", // an intake refers to its queue, so it goes before the queues (its cycles, mailbox state, attachments and grants cascade)
        "DELETE r FROM queues.QueueItemRuns r JOIN queues.QueueItems i ON i.ItemId = r.ItemId JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.TenantId = @T;",
        "DELETE i FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.TenantId = @T;",
        "DELETE FROM queues.WorkQueues WHERE TenantId = @T;",
        "DELETE FROM artifacts.ArtifactAccessLog WHERE TenantId = @T;",
        "DELETE FROM artifacts.Artifacts WHERE TenantId = @T;",
        "DELETE FROM artifacts.TenantArtifactSettings WHERE TenantId = @T;",
        "DELETE s FROM hitl.SlaEscalations s JOIN hitl.ApprovalTasks a ON a.ApprovalTaskId = s.ApprovalTaskId JOIN execution.RunHistory r ON r.RunId = a.RunId WHERE r.TenantId = @T;",
        "DELETE n FROM hitl.NotificationLog n JOIN hitl.ApprovalTasks a ON a.ApprovalTaskId = n.ApprovalTaskId JOIN execution.RunHistory r ON r.RunId = a.RunId WHERE r.TenantId = @T;",
        "DELETE a FROM hitl.ApprovalTasks a JOIN execution.RunHistory r ON r.RunId = a.RunId WHERE r.TenantId = @T;",
        "DELETE x FROM execution.NodeExecutionLog x JOIN execution.RunHistory r ON r.RunId = x.RunId WHERE r.TenantId = @T;",
        "DELETE x FROM execution.EmailSends x WHERE x.TenantId = @T;",
        "DELETE x FROM intake.MessageArtifactGrants x WHERE x.TenantId = @T;",
        "DELETE x FROM knowledge.RunArtifacts x JOIN execution.RunHistory r ON r.RunId = x.RunId WHERE r.TenantId = @T;",
        "DELETE x FROM security.SessionRecordingIndex x JOIN execution.RunHistory r ON r.RunId = x.RunId WHERE r.TenantId = @T;",
        // Works only because tests connect as dbo (the application role is DENY DELETE on security.CredentialAuditLog). Test database only (TestDatabase.cs refuses AgentPlatformDev); audit.* is never touched.
        "DELETE x FROM security.CredentialAuditLog x JOIN execution.RunHistory r ON r.RunId = x.RunId WHERE r.TenantId = @T;",
        "DELETE x FROM security.CredentialLeases x WHERE x.TenantId = @T;",
        "DELETE ri FROM execution.RunInputs ri JOIN execution.RunHistory r ON r.RunId = ri.RunId WHERE r.TenantId = @T;",
        "DELETE ro FROM execution.RunOutputs ro JOIN execution.RunHistory r ON r.RunId = ro.RunId WHERE r.TenantId = @T;",
        "DELETE rc FROM execution.RunCancellationRequests rc JOIN execution.RunHistory r ON r.RunId = rc.RunId WHERE r.TenantId = @T;",
        "UPDATE execution.RunHistory SET RerunOfRunId = NULL WHERE TenantId = @T AND RerunOfRunId IS NOT NULL;",
        "DELETE FROM execution.RunHistory WHERE TenantId = @T;",
        // Triggers go after the runs: execution.RunHistory.TriggerId has a foreign key to them (build-run-origin tests seed trigger-started runs).
        "DELETE f FROM registry.TriggerFireLog f JOIN registry.Triggers t ON t.TriggerId = f.TriggerId JOIN registry.WorkflowDefinitions w ON w.WorkflowId = t.WorkflowId WHERE w.TenantId = @T;",
        "DELETE t FROM registry.Triggers t JOIN registry.WorkflowDefinitions w ON w.WorkflowId = t.WorkflowId WHERE w.TenantId = @T;",
        "DELETE ph FROM registry.PromotionHistory ph JOIN registry.WorkflowDefinitions w ON w.WorkflowId = ph.WorkflowId WHERE w.TenantId = @T;",
        "DELETE wp FROM registry.WorkflowPromotions wp JOIN registry.WorkflowDefinitions w ON w.WorkflowId = wp.WorkflowId WHERE w.TenantId = @T;",
        "DELETE d FROM registry.CredentialScopeDeclarations d JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = d.WorkflowVersionId JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId WHERE w.TenantId = @T;",
        "DELETE FROM studio.ChatSessions WHERE TenantId = @T;",
        "DELETE FROM studio.WorkflowComments WHERE TenantId = @T;",
        "DELETE FROM studio.WorkflowLayouts WHERE TenantId = @T;",
        "DELETE v FROM registry.WorkflowVersions v JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId WHERE w.TenantId = @T;",
        "DELETE FROM registry.WorkflowDefinitions WHERE TenantId = @T;",
        "DELETE FROM connectors.RelationalQueryTestPayloads WHERE TenantId = @T;",
        "DELETE FROM connectors.RelationalIntrospectionJobs WHERE TenantId = @T;",
        "DELETE FROM connectors.ConnectionSubmissionLinks WHERE TenantId = @T;", // build-simple-approvals: refers to the link revisions below and to the submissions
        "DELETE FROM connectors.ProjectConnectionLinkOperations WHERE TenantId = @T;",
        "UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = NULL WHERE TenantId = @T AND ApprovedRevisionId IS NOT NULL;",
        "DELETE FROM connectors.ProjectConnectionLinkRevisions WHERE TenantId = @T;",
        "DELETE FROM connectors.ProjectConnectionLinks WHERE TenantId = @T;",
        "DELETE FROM assets.Assets WHERE TenantId = @T;",
    };

    /// <summary>Runs every purge statement against one locked tenant.</summary>
    /// <param name="tenantId">Test Settings or Test Isolation, whose lock the caller holds.</param>
    /// <returns>A task that completes when every statement ran or was refused.</returns>
    /// <exception cref="ArgumentException">The tenant is not one of the two lockable fixed tenants.</exception>
    /// <remarks>Steps: 1. Refuse any tenant other than Test Settings and Test Isolation. 2. Open one connection. 3. Run each statement; a SqlException is traced as a warning and the next statement still runs.</remarks>
    public static async Task PurgeAsync(Guid tenantId)
    {
        if (tenantId != FixedTestData.TestSettings && tenantId != FixedTestData.TestIsolation)
        {
            throw new ArgumentException("Only the Test Settings and Test Isolation tenants can be purged.", nameof(tenantId));
        }

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync().ConfigureAwait(false);
        foreach (var statement in Statements)
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.CommandTimeout = 120;
                command.Parameters.AddWithValue("@T", tenantId);
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (SqlException ex)
            {
                var description = $"{Describe(statement)} refused (SQL error {ex.Number}): {ex.Message}";
                Failures.Enqueue(description);
                System.Diagnostics.Trace.TraceWarning($"Locked-tenant purge statement {description}");
            }
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> Failures = new();

    /// <summary>Takes (and clears) the refused-statement descriptions collected by PurgeAsync in this process, so a hold can name them in its own trace or failure message.</summary>
    /// <returns>One line per refused statement, naming the statement text and its SQL error; empty when every statement ran.</returns>
    /// <remarks>Steps: 1. Dequeue every collected description. 2. Return them as an array.</remarks>
    public static string[] TakeFailures()
    {
        var list = new List<string>();
        while (Failures.TryDequeue(out var item))
        {
            list.Add(item);
        }

        return list.ToArray();
    }

    /// <summary>Shortens a statement to its target table for a failure message.</summary>
    /// <param name="statement">The purge statement text.</param>
    /// <returns>For example "DELETE/UPDATE on hitl.ApprovalTasks" (the first schema-qualified table after FROM or UPDATE), or the first 80 characters.</returns>
    /// <remarks>Steps: 1. Find the first schema.Table after FROM or UPDATE. 2. Fall back to the statement prefix.</remarks>
    private static string Describe(string statement)
    {
        var match = System.Text.RegularExpressions.Regex.Match(statement, @"\b(?:FROM|UPDATE)\s+([A-Za-z]+\.[A-Za-z]+)");
        return match.Success ? $"[{statement.Split(' ')[0]} on {match.Groups[1].Value}]" : $"[{statement[..Math.Min(80, statement.Length)]}]";
    }
}
