// File: RunEndClassifier.cs
// The rule that decides when a run that ended on its own is reported Cancelled instead of
// Completed (component-technical-specification.md section 22, decision C3). It is deliberately a
// small, pure, separate class so the owner can review - or reverse - the rule without touching the
// orchestration:
//
//   The platform flow atlas (section 03) and ref.RunStatusCodes say a REJECTED approval leads to
//   Cancelled ("Terminated by an operator or rejection"). The code used to end such a run Completed
//   with Succeeded=false. The atlas governs, so:
//     - a run whose approval was rejected AND whose path ends at a terminal node with a Failed
//       outcome ends Cancelled (reason "ApprovalRejected");
//     - a graph that routes the rejection onward to a Succeeded terminal (for example a "notify and
//       finish" path) stays Completed: the author chose that ending.
//   A run that fails for any other reason, including a rejection followed by a failing step that is
//   not a terminal node, stays Failed/Completed-unsuccessful exactly as before.
//
// Every input is already recorded in the run's history (the approval node's resumed result and the
// final node), so classifying is deterministic on replay.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

/// <summary>Classifies how a run that stopped by itself should be reported.</summary>
public static class RunEndClassifier
{
    /// <summary>The reason recorded when a person (or the platform on their behalf) asked the run to stop.</summary>
    public const string CancellationRequested = "CancellationRequested";

    /// <summary>The reason recorded when a rejected approval ended the run.</summary>
    public const string ApprovalRejected = "ApprovalRejected";

    /// <summary>Whether a node result is a human approval that resumed with a Rejected decision.</summary>
    /// <param name="nodeType">The node's type.</param>
    /// <param name="result">The result of the node's resumed activity.</param>
    /// <returns><see langword="true"/> for an approval.human node whose decision was Rejected.</returns>
    public static bool IsRejectedApproval(string nodeType, NodeResult result)
    {
        if (!string.Equals(nodeType, HumanApprovalNodeExecutor.NodeType, StringComparison.Ordinal)
            || result.Status != NodeExecutionStatus.Succeeded
            || string.IsNullOrWhiteSpace(result.OutputPayloadJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(result.OutputPayloadJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("decision", out var decision)
                && decision.ValueKind == JsonValueKind.String
                && string.Equals(decision.GetString(), "Rejected", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Decides whether a run that ended on its own should be reported Cancelled because an approval was rejected.</summary>
    /// <param name="approvalRejected">Whether any approval node of the run resumed Rejected.</param>
    /// <param name="finalOutcome">The routing outcome of the last node the run executed.</param>
    /// <param name="finalNodeIsTerminal">Whether that last node is a terminal node.</param>
    /// <returns><see cref="ApprovalRejected"/> when the run should read Cancelled; otherwise <see langword="null"/>.</returns>
    public static string? ClassifyRejection(bool approvalRejected, NodeOutcome finalOutcome, bool finalNodeIsTerminal) =>
        approvalRejected && finalOutcome == NodeOutcome.Failed && finalNodeIsTerminal ? ApprovalRejected : null;
}
