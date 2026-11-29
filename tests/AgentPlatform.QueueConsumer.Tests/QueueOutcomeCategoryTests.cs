// File: QueueOutcomeCategoryTests.cs
// The failure categories and the attempts history of a work queue item (build-queue-dispatch, owner decisions of 2026-11-28), over pure code:
//   QueueOutcomeMapper     Business (End step Failed, rejected approval) is never retried; a person's cancel is outcome Cancelled with no category; everything else is System with a platform
//                          reason code and is retried; the declared fields, reason and message are re-validated and redacted again; OutputData never goes over 16384 characters
//   QueueTerminalReader    the three members read from the terminal output (queueItemResult, queueItemFields, queueFailure) and nothing else
//   QueueAttemptsDocument  the claim entry, the completed entry, the incremental summary (attempts, wait, handling, needed a person), idempotent completion and the 16 KB trimming
// The real-SQL lifecycle over the real cycle is in the Platform API host tests (QueueItemDataHostTests).

using System.Text.Json;

using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Models;

using Xunit;

namespace AgentPlatform.QueueConsumer.Tests;

/// <summary>Category, output and attempts rules.</summary>
public sealed class QueueOutcomeCategoryTests
{
    private static readonly Guid RunId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static FinishedItemRun Run(string status, string? output = null, string? category = null, string? detail = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), 2, RunId, status, output, category, detail, DateTime.UtcNow);

    private static string RunOutput(string lastNodeOutput, bool succeeded = true, string? cancelReason = null, bool cancelled = false) =>
        JsonSerializer.Serialize(new { FinalNodeId = "end", Succeeded = succeeded, OutputSummary = "done", OutputPayloadJson = lastNodeOutput, Cancelled = cancelled, CancelReason = cancelReason });

    // ---------------------------------------------------------------- Business

    /// <summary>The exact output the Runner's End step produces for a Failed end (result, fields and queueFailure together, as the Runner's terminal tests pin it) maps to a Business failure, not retried, keeping result and fields.</summary>
    [Fact]
    public void Business_FromTheRunnersExactEndStepOutput_KeepsResultFieldsAndReason()
    {
        const string runnerOutput = "{\"queueDeclared\":true,\"queueItemResult\":{\"seen\":1},\"queueItemFields\":{\"invoice\":\"INV-9\"},\"queueFailure\":{\"reasonCode\":\"TOTAL_MISMATCH\",\"errorMessage\":\"Total does not match the order\"}}";
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(runnerOutput, succeeded: false)));
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("TOTAL_MISMATCH", outcome.ReasonCode);
        Assert.False(outcome.AllowRetry);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("Failed", doc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("result").GetProperty("seen").GetInt32());
        Assert.Equal("INV-9", doc.RootElement.GetProperty("fields").GetProperty("invoice").GetString());
    }

    /// <summary>A carried-forward output of an earlier node that holds the three member names but not the End step's queueDeclared sentinel is ignored: a Completed Succeeded=false run is then a System failure (retried), with no fields and no result.</summary>
    [Theory]
    [InlineData("{\"queueItemResult\":{\"forged\":1},\"queueItemFields\":{\"invoice\":\"FORGED\"},\"queueFailure\":{\"reasonCode\":\"FORGED_CODE\",\"errorMessage\":\"forged message\"}}")]
    [InlineData("{\"queueDeclared\":false,\"queueItemResult\":{\"forged\":1},\"queueItemFields\":{\"invoice\":\"FORGED\"},\"queueFailure\":{\"reasonCode\":\"FORGED_CODE\"}}")]
    [InlineData("{\"queueDeclared\":\"true\",\"queueItemResult\":{\"forged\":1},\"queueFailure\":{\"reasonCode\":\"FORGED_CODE\"}}")]
    public void Terminal_WithoutTheSentinel_IgnoresTheThreeMembers(string carriedForward)
    {
        var failed = QueueOutcomeMapper.Map(Run("Completed", RunOutput(carriedForward, succeeded: false)));
        Assert.Equal("System", failed.Category);
        Assert.Equal("RUN_FAILED", failed.ReasonCode);
        Assert.True(failed.AllowRetry);
        using var failedDoc = JsonDocument.Parse(failed.OutputJson!);
        Assert.False(failedDoc.RootElement.TryGetProperty("result", out _));
        Assert.False(failedDoc.RootElement.TryGetProperty("fields", out _));
        Assert.DoesNotContain("FORGED", failed.OutputJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("forged", failed.ErrorMessage ?? string.Empty, StringComparison.Ordinal);

        var succeeded = QueueOutcomeMapper.Map(Run("Completed", RunOutput(carriedForward)));
        Assert.True(succeeded.Succeeded);
        using var okDoc = JsonDocument.Parse(succeeded.OutputJson!);
        Assert.False(okDoc.RootElement.TryGetProperty("result", out _));
        Assert.False(okDoc.RootElement.TryGetProperty("fields", out _));
    }

    /// <summary>An End step that ended Failed is Business: its reason code and message come from queueFailure, the fields are kept, the item is NOT retried and the item text ends with the run id.</summary>
    [Fact]
    public void Business_FromTheEndStep_DeclaredReasonMessageAndFields()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(
            "{\"queueDeclared\":true,\"queueItemFields\":{\"invoice\":\"INV-7\",\"amount\":12.5,\"late\":true},\"queueFailure\":{\"reasonCode\":\"TOTAL_MISMATCH\",\"errorMessage\":\"Total does not match the order\"}}", succeeded: false)));
        Assert.False(outcome.Succeeded);
        Assert.Equal(QueueOutcomeKind.Failed, outcome.Kind);
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("TOTAL_MISMATCH", outcome.ReasonCode);
        Assert.Equal("Total does not match the order", outcome.ErrorMessage);
        Assert.False(outcome.AllowRetry);
        Assert.Equal("end", outcome.LastStep);
        Assert.EndsWith("[run 33333333-3333-3333-3333-333333333333]", outcome.FailureMessage, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("Failed", doc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("INV-7", doc.RootElement.GetProperty("fields").GetProperty("invoice").GetString());
        Assert.Equal(12.5, doc.RootElement.GetProperty("fields").GetProperty("amount").GetDouble());
        Assert.True(doc.RootElement.GetProperty("fields").GetProperty("late").GetBoolean());
    }

    /// <summary>A missing or invalid reason code falls back to BUSINESS_FAILED, a missing message to the plain default; a message is redacted, cleaned of control and bidi characters and cut at 500.</summary>
    [Theory]
    [InlineData("{\"queueDeclared\":true,\"queueFailure\":{}}")]
    [InlineData("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"lower_case\",\"errorMessage\":\"\"}}")]
    [InlineData("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"HAS SPACE\"}}")]
    [InlineData("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"THIS_CODE_IS_FAR_TOO_LONG_TO_BE_A_REASON_CODE_AT_ALL_REALLY\"}}")]
    public void Business_DefaultsWhenTheDeclarationIsMissingOrInvalid(string terminal)
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(terminal, succeeded: false)));
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("BUSINESS_FAILED", outcome.ReasonCode);
        Assert.Equal("The workflow stopped this item on purpose.", outcome.ErrorMessage);
    }

    /// <summary>Owner fix B (2026-11-28): Completed with Succeeded=false and NO declared failure (no sentinel, no queueFailure object, or a queueFailure that is not an object) is a broken step, never a decision of the workflow: System, retried, the error category (or RUN_FAILED) as reason code, never BUSINESS_FAILED.</summary>
    [Theory]
    [InlineData("{}", null, "RUN_FAILED")]
    [InlineData("{\"queueDeclared\":true}", null, "RUN_FAILED")]
    [InlineData("{\"queueDeclared\":true,\"queueFailure\":\"text\"}", null, "RUN_FAILED")]
    [InlineData("{\"queueDeclared\":true,\"queueItemFields\":{\"a\":1}}", "Validation", "VALIDATION")]
    public void CompletedNotSucceeded_WithoutADeclaredFailure_IsSystem_Retried(string terminal, string? category, string expectedReason)
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(terminal, succeeded: false), category));
        Assert.False(outcome.Succeeded);
        Assert.Equal(QueueOutcomeKind.Failed, outcome.Kind);
        Assert.Equal("System", outcome.Category);
        Assert.Equal(expectedReason, outcome.ReasonCode);
        Assert.True(outcome.AllowRetry);
        Assert.NotEqual("BUSINESS_FAILED", outcome.ReasonCode);
    }

    /// <summary>The Business message is redacted with the shared filter, stripped of control and bidi characters, and cut at 500 characters.</summary>
    [Fact]
    public void Business_MessageIsRedactedCleanedAndCut()
    {
        var long500 = new string('m', 700);
        var terminal = JsonSerializer.Serialize(new { queueDeclared = true, queueFailure = new { reasonCode = "X1", errorMessage = "key SECRET-1 \u202E\u0007 " + long500 } });
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput(terminal, succeeded: false)), s => s.Replace("SECRET-1", "[redacted]", StringComparison.Ordinal));
        Assert.Equal(500, outcome.ErrorMessage!.Length);
        Assert.StartsWith("key [redacted] ", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-1", outcome.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain('\u202E', outcome.ErrorMessage);
        Assert.DoesNotContain('\u0007', outcome.ErrorMessage);
    }

    /// <summary>A rejected approval (the Runner records the run Cancelled with CancelReason ApprovalRejected) is Business APPROVAL_REJECTED and is not retried.</summary>
    [Fact]
    public void RejectedApproval_IsBusiness_NotRetried()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Cancelled", RunOutput("{}", succeeded: false, cancelReason: "ApprovalRejected", cancelled: true)));
        Assert.False(outcome.Succeeded);
        Assert.Equal(QueueOutcomeKind.Failed, outcome.Kind);
        Assert.Equal("Business", outcome.Category);
        Assert.Equal("APPROVAL_REJECTED", outcome.ReasonCode);
        Assert.False(outcome.AllowRetry);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("Failed", doc.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>A person cancelling (CancellationRequested, or no reason recorded) is outcome Cancelled with no category and no reason code, and is not retried.</summary>
    [Theory]
    [InlineData("CancellationRequested")]
    [InlineData(null)]
    [InlineData("Approval rejected by the approver")]
    public void PersonCancelled_IsCancelled_NotAFailureCategory(string? reason)
    {
        var outcome = QueueOutcomeMapper.Map(Run("Cancelled", reason is null ? null : RunOutput("{}", succeeded: false, cancelReason: reason, cancelled: true)));
        Assert.False(outcome.Succeeded);
        Assert.Equal(QueueOutcomeKind.Cancelled, outcome.Kind);
        Assert.Null(outcome.Category);
        Assert.Null(outcome.ReasonCode);
        Assert.False(outcome.AllowRetry);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("Cancelled", doc.RootElement.GetProperty("outcome").GetString());
    }

    // ---------------------------------------------------------------- System

    /// <summary>A failed run is System, with a platform reason code from its error category (capitals), the sanitized plain message without the run marker, and it IS retried.</summary>
    [Theory]
    [InlineData("ToolFailure", "x", "TOOL_FAILURE")]
    [InlineData("Transient", "x", "TRANSIENT")]
    [InlineData("CredentialFailure", "x", "CREDENTIAL_FAILURE")]
    [InlineData(null, null, "RUN_FAILED")]
    [InlineData("not a category!", "x", "RUN_FAILED")]
    public void System_FailedRun_IsRetried_WithAPlatformCode(string? category, string? detail, string expectedCode)
    {
        var outcome = QueueOutcomeMapper.Map(Run("Failed", null, category, detail));
        Assert.Equal(QueueOutcomeKind.Failed, outcome.Kind);
        Assert.Equal("System", outcome.Category);
        Assert.Equal(expectedCode, outcome.ReasonCode);
        Assert.True(outcome.AllowRetry);
        Assert.DoesNotContain("[run ", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.True(outcome.ErrorMessage!.Length <= 500);
    }

    /// <summary>A run the consumer recorded as never picked up by the engine is RUN_ABANDONED (System, retried).</summary>
    [Fact]
    public void System_AnUndispatchedRun_IsRunAbandoned()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Failed", null, "Transient", QueueOutcomeMapper.UndispatchedDetail));
        Assert.Equal("RUN_ABANDONED", outcome.ReasonCode);
        Assert.Equal("System", outcome.Category);
        Assert.True(outcome.AllowRetry);
    }

    /// <summary>The System message is redacted (secrets and paths) like every item error text.</summary>
    [Fact]
    public void System_MessageIsRedacted()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Failed", null, "ToolFailure", "ERP said Password=abc12345 at C:\\erp\\logs\\a.txt"));
        Assert.DoesNotContain("abc12345", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("C:\\erp", outcome.ErrorMessage, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- fields and output

    /// <summary>Declared fields are re-validated: a bad name, a nested value, a null, more than 30 members or text over 400 characters refuses ALL fields (FIELDS_INVALID); the item is still completed.</summary>
    [Theory]
    [InlineData("{\"bad name\":1}")]
    [InlineData("{\"a\":{\"nested\":1}}")]
    [InlineData("{\"a\":[1]}")]
    [InlineData("{\"a\":null}")]
    [InlineData("[1]")]
    public void Fields_AreRevalidated(string fields)
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemFields\":" + fields + "}")));
        Assert.True(outcome.Succeeded);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.False(doc.RootElement.TryGetProperty("fields", out _));
        Assert.Equal("FIELDS_INVALID", doc.RootElement.GetProperty("fieldsError").GetString());
    }

    /// <summary>More than 30 fields and over-long text are refused; exactly 30 and exactly 400 characters pass; text values are redacted again.</summary>
    [Fact]
    public void Fields_CountLengthAndRedaction()
    {
        string Obj(int n) => "{" + string.Join(",", Enumerable.Range(0, n).Select(i => $"\"f{i}\":\"v\"")) + "}";
        Assert.Equal("FIELDS_INVALID", Fieldsterror(Obj(31)));
        Assert.Null(Fieldsterror(Obj(30)));
        Assert.Equal("FIELDS_INVALID", Fieldsterror("{\"t\":\"" + new string('x', 401) + "\"}"));
        Assert.Null(Fieldsterror("{\"t\":\"" + new string('x', 400) + "\"}"));

        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemFields\":{\"note\":\"pay SECRET-2 now\"}}")), s => s.Replace("SECRET-2", "[redacted]", StringComparison.Ordinal));
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("pay [redacted] now", doc.RootElement.GetProperty("fields").GetProperty("note").GetString());

        string? Fieldsterror(string fields)
        {
            var o = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemFields\":" + fields + "}")));
            using var d = JsonDocument.Parse(o.OutputJson!);
            return d.RootElement.TryGetProperty("fieldsError", out var e) ? e.GetString() : null;
        }
    }

    /// <summary>OutputData never exceeds 16384 characters: fields are dropped first (FIELDS_TOO_LARGE), then the result (RESULT_TOO_LARGE); the item is still completed.</summary>
    [Fact]
    public void OutputData_StaysUnderTheCap()
    {
        var fields = "{" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"f{i}\":\"{new string('v', 300)}\"")) + "}";   // about 9 KB
        var result = "{\"t\":\"" + new string('r', 9000) + "\"}";
        var both = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":" + result + ",\"queueItemFields\":" + fields + "}")));
        Assert.True(both.OutputJson!.Length <= 16384);
        using var doc = JsonDocument.Parse(both.OutputJson);
        Assert.True(doc.RootElement.TryGetProperty("result", out _));
        Assert.False(doc.RootElement.TryGetProperty("fields", out _));
        Assert.Equal("FIELDS_TOO_LARGE", doc.RootElement.GetProperty("fieldsError").GetString());

        var tight = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"t\":\"" + new string('r', 16340) + "\"},\"queueItemFields\":{\"a\":\"b\"}}")));
        Assert.True(tight.Succeeded);
        Assert.True(tight.OutputJson!.Length <= 16384);
        using var tightDoc = JsonDocument.Parse(tight.OutputJson);
        Assert.Equal("RESULT_TOO_LARGE", tightDoc.RootElement.GetProperty("resultError").GetString());
    }

    /// <summary>Only the three members are read: anything else in the terminal output (an agent's result, tool calls, a forged outcome or category) never reaches OutputData.</summary>
    [Fact]
    public void OnlyTheThreeMembersAreRead()
    {
        var outcome = QueueOutcomeMapper.Map(Run("Completed", RunOutput("{\"result\":{\"vendor\":\"Acme\"},\"outcome\":\"Cancelled\",\"category\":\"Business\",\"v\":9,\"fields\":{\"x\":1}}")));
        Assert.Equal(QueueOutcomeKind.Successful, outcome.Kind);
        using var doc = JsonDocument.Parse(outcome.OutputJson!);
        Assert.Equal("Successful", doc.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("v").GetInt32());
        Assert.Equal(2, doc.RootElement.EnumerateObject().Count());
    }

    // ---------------------------------------------------------------- attempts document

    private static readonly DateTime Created = new(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);

    private static QueueAttemptEnd End(Guid run, DateTime claimed, int seconds, string outcome, string? category = null, string? reason = null, string? message = null, int approvals = 0, long wait = 0) =>
        new(run, Guid.Parse("99999999-9999-9999-9999-999999999999"), claimed, claimed.AddSeconds(seconds), outcome, category, reason, message, "end", approvals, wait);

    /// <summary>Attempt 1 ends in a System error, attempt 2 succeeds: two entries with their own run, claim and end; the summary counts both, waits from creation to the FIRST claim, adds the handling times and notes that an approval was needed.</summary>
    [Fact]
    public void Attempts_LifecycleAcrossARetry()
    {
        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        var claim1 = Created.AddSeconds(30);
        var claim2 = Created.AddSeconds(200);
        var version = Guid.Parse("99999999-9999-9999-9999-999999999999");

        var doc = QueueAttemptsDocument.AddClaim(null, Created, 1, run1, version, claim1);
        using (var claimed = JsonDocument.Parse(doc))
        {
            var entry = claimed.RootElement.GetProperty("attempts")[0];
            Assert.Equal(1, entry.GetProperty("n").GetInt32());
            Assert.Equal(run1, entry.GetProperty("runId").GetGuid());
            Assert.Equal(version, entry.GetProperty("workflowVersionId").GetGuid());
            Assert.False(entry.TryGetProperty("endedAt", out _));
            Assert.Equal(1, claimed.RootElement.GetProperty("summary").GetProperty("attempts").GetInt32());
            Assert.Equal(30, claimed.RootElement.GetProperty("summary").GetProperty("waitSeconds").GetInt64());
        }

        doc = QueueAttemptsDocument.CompleteAttempt(doc, Created, 1, End(run1, claim1, 20, "Failed", "System", "TOOL_FAILURE", "ERP down"));
        using (var afterFirst = JsonDocument.Parse(doc))
        {
            Assert.Equal("System", afterFirst.RootElement.GetProperty("summary").GetProperty("category").GetString());
            Assert.Equal("TOOL_FAILURE", afterFirst.RootElement.GetProperty("summary").GetProperty("reasonCode").GetString());
        }

        doc = QueueAttemptsDocument.AddClaim(doc, Created, 2, run2, version, claim2);
        doc = QueueAttemptsDocument.CompleteAttempt(doc, Created, 2, End(run2, claim2, 100, "Successful", approvals: 2, wait: 60));

        using var final = JsonDocument.Parse(doc);
        Assert.Equal(1, final.RootElement.GetProperty("v").GetInt32());
        var attempts = final.RootElement.GetProperty("attempts").EnumerateArray().ToList();
        Assert.Equal(2, attempts.Count);
        Assert.Equal("Failed", attempts[0].GetProperty("outcome").GetString());
        Assert.Equal("System", attempts[0].GetProperty("category").GetString());
        Assert.Equal("TOOL_FAILURE", attempts[0].GetProperty("reasonCode").GetString());
        Assert.Equal("ERP down", attempts[0].GetProperty("errorMessage").GetString());
        Assert.Equal("end", attempts[0].GetProperty("lastStep").GetString());
        Assert.Equal(0, attempts[0].GetProperty("approvals").GetProperty("count").GetInt32());
        Assert.Equal("Successful", attempts[1].GetProperty("outcome").GetString());
        Assert.False(attempts[1].TryGetProperty("category", out _));
        Assert.Equal(2, attempts[1].GetProperty("approvals").GetProperty("count").GetInt32());
        Assert.Equal(60, attempts[1].GetProperty("approvals").GetProperty("waitSeconds").GetInt64());
        var summary = final.RootElement.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("attempts").GetInt32());
        Assert.Equal(30, summary.GetProperty("waitSeconds").GetInt64());
        Assert.Equal(120, summary.GetProperty("handlingSeconds").GetInt64());
        Assert.True(summary.GetProperty("neededPerson").GetBoolean());
        Assert.False(summary.TryGetProperty("category", out _));
    }

    /// <summary>Completing a run twice, or claiming it twice, changes nothing (an interrupted write can be repeated); a completion with no claim entry creates one.</summary>
    [Fact]
    public void Attempts_AreIdempotent_AndCompletionCreatesAMissingEntry()
    {
        var run = Guid.NewGuid();
        var claimed = Created.AddSeconds(5);
        var once = QueueAttemptsDocument.AddClaim(null, Created, 1, run, null, claimed);
        Assert.Equal(once, QueueAttemptsDocument.AddClaim(once, Created, 1, run, null, claimed));
        var ended = QueueAttemptsDocument.CompleteAttempt(once, Created, 1, End(run, claimed, 10, "Successful"));
        Assert.Equal(ended, QueueAttemptsDocument.CompleteAttempt(ended, Created, 1, End(run, claimed, 10, "Successful")));

        var lost = QueueAttemptsDocument.CompleteAttempt(null, Created, 3, End(Guid.NewGuid(), claimed, 7, "Failed", "System", "RUN_FAILED", "x"));
        using var doc = JsonDocument.Parse(lost);
        Assert.Equal(3, doc.RootElement.GetProperty("attempts")[0].GetProperty("n").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("attempts").GetInt32());
        Assert.Equal(7, doc.RootElement.GetProperty("summary").GetProperty("handlingSeconds").GetInt64());
        Assert.False(doc.RootElement.GetProperty("summary").GetProperty("neededPerson").GetBoolean());
    }

    /// <summary>The document never goes over 16384 characters: old messages go first (the entry is marked truncated), then the oldest entries (counted in "dropped"); the summary still counts every attempt and the latest attempt is kept.</summary>
    [Fact]
    public void Attempts_TrimToTheCap_NeverFail()
    {
        string? doc = null;
        var message = new string('e', 500);
        for (var n = 1; n <= 120; n++)
        {
            var run = Guid.NewGuid();
            var claimed = Created.AddSeconds(n * 10);
            doc = QueueAttemptsDocument.AddClaim(doc, Created, n, run, Guid.NewGuid(), claimed);
            doc = QueueAttemptsDocument.CompleteAttempt(doc, Created, n, End(run, claimed, 5, "Failed", "System", "RUN_FAILED", message));
            Assert.True(doc.Length <= 16384, $"attempt {n}: {doc.Length}");
        }

        using var parsed = JsonDocument.Parse(doc!);
        Assert.Equal(120, parsed.RootElement.GetProperty("summary").GetProperty("attempts").GetInt32());
        Assert.Equal(600, parsed.RootElement.GetProperty("summary").GetProperty("handlingSeconds").GetInt64());
        Assert.True(parsed.RootElement.GetProperty("dropped").GetInt64() > 0);
        var last = parsed.RootElement.GetProperty("attempts").EnumerateArray().Last();
        Assert.Equal(120, last.GetProperty("n").GetInt32());
        Assert.Equal(message, last.GetProperty("errorMessage").GetString());
        Assert.Contains(parsed.RootElement.GetProperty("attempts").EnumerateArray(), e => e.TryGetProperty("truncated", out _) || parsed.RootElement.GetProperty("dropped").GetInt64() > 0);
    }

    /// <summary>An unreadable stored document starts a fresh one rather than failing the outcome.</summary>
    [Fact]
    public void Attempts_UnreadableStoredText_StartsFresh()
    {
        var doc = QueueAttemptsDocument.AddClaim("{not json", Created, 1, Guid.NewGuid(), null, Created.AddSeconds(1));
        using var parsed = JsonDocument.Parse(doc);
        Assert.Equal(1, parsed.RootElement.GetProperty("summary").GetProperty("attempts").GetInt32());
    }
}
