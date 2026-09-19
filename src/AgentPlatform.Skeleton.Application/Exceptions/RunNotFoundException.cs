// File: RunNotFoundException.cs
// Use-case-level exception for "no run exists with this id." Lives in Application
// (not Domain) because "a run" is an Application/Infrastructure concept in this
// skeleton - the Domain layer only models the graph, never a run of it.

using System;

namespace AgentPlatform.Skeleton.Application.Exceptions;

/// <summary>Thrown by <see cref="Interfaces.IRunStatusReader"/> when the requested run id does not exist.</summary>
public sealed class RunNotFoundException : Exception
{
    /// <summary>The run id that could not be found.</summary>
    public string RunId { get; }

    /// <summary>Creates the exception for a specific missing run id.</summary>
    /// <param name="runId">The run id that was looked up and not found.</param>
    public RunNotFoundException(string runId)
        : base($"No run found with id '{runId}'.")
    {
        RunId = runId;
    }
}
