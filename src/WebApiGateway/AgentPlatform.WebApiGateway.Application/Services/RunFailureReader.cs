// File: RunFailureReader.cs
// Reads, from a run's recorded output, the step the run stopped on and why (build-run-failure-status).
// The Runner's WorkflowRunOutput carries FailedNodeId, FailedNodeName and FailureReason only for a run that was
// started with FailureStopsRun and then ended Failed; for every other output (including every output recorded before
// the fields existed) they are absent and this returns null. Pure: no I/O.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Dtos;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Extracts the failed step and reason from a run's output JSON.</summary>
public static class RunFailureReader
{
    /// <summary>Longest reason read; the Runner already caps it, so this only bounds a hand-edited or foreign output.</summary>
    private const int MaxReasonLength = 500;

    /// <summary>Whether a run's recorded output says the run ended Failed on a named step.</summary>
    /// <param name="outputPayloadJson">The run's recorded output, or null.</param>
    /// <returns>True when the output names a failed step.</returns>
    public static bool IsFailedOutput(string? outputPayloadJson) => FromOutput(outputPayloadJson) is not null;

    /// <summary>Reads the failure from a run's output.</summary>
    /// <param name="outputPayloadJson">The run's recorded output, or null.</param>
    /// <returns>The failed step and reason, or null when the output names no failed step or is unreadable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the output; anything that is not a JSON object counts as "no failure recorded".
    /// 2. Read FailedNodeId, FailedNodeName and FailureReason case-insensitively; no FailedNodeId means no failure.
    /// 3. The name falls back to the id, and the reason is capped.
    /// </remarks>
    public static RunFailure? FromOutput(string? outputPayloadJson)
    {
        if (string.IsNullOrWhiteSpace(outputPayloadJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(outputPayloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? id = null, name = null, reason = null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                switch (property.Name.ToLowerInvariant())
                {
                    case "failednodeid":
                        id = property.Value.GetString();
                        break;
                    case "failednodename":
                        name = property.Value.GetString();
                        break;
                    case "failurereason":
                        reason = property.Value.GetString();
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            var cappedReason = reason is { Length: > MaxReasonLength } ? reason[..MaxReasonLength] + "..." : reason;
            return new RunFailure(id, string.IsNullOrWhiteSpace(name) ? id : name, cappedReason);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
