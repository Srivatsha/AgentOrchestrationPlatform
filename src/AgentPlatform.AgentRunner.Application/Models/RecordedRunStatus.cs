// File: RecordedRunStatus.cs
// The run statuses the Runner itself records into execution.RunHistory. It is a subset of the
// eight ref.RunStatusCodes: Queued and Dispatched are written by the Gateway before the Runner
// sees the run, so the Runner never records them. There is deliberately no ninth status.

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>A status the Runner records for a run, named exactly like its <c>ref.RunStatusCodes</c> row.</summary>
public enum RecordedRunStatus
{
    /// <summary>A worker is executing the run (also: back from Paused or Retrying).</summary>
    Running,

    /// <summary>The run is suspended on a human-approval wait.</summary>
    Paused,

    /// <summary>A node failed an attempt and the run is waiting to try it again.</summary>
    Retrying,

    /// <summary>Final: the run reached its end without being cancelled.</summary>
    Completed,

    /// <summary>Final: the run faulted before it could end normally.</summary>
    Failed,

    /// <summary>Final: the run was cancelled, or ended by a rejected approval.</summary>
    Cancelled,
}
