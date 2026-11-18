// File: StartRunResult.cs
// Use-case output for starting a run. A thin wrapper around the new run's id, kept
// as its own type (rather than returning a bare string) so the port's contract can
// grow (e.g. an initial status) without changing IRunStarter's signature.

namespace AgentPlatform.Skeleton.Application.Dtos;

/// <summary>Result of <see cref="Interfaces.IRunStarter.StartRunAsync"/>.</summary>
/// <param name="RunId">
/// The identifier of the newly created run. In this skeleton this is the same
/// value as the underlying Durable Task Framework orchestration instance id -
/// Infrastructure owns that mapping, Application only knows it as an opaque string.
/// </param>
public sealed record StartRunResult(string RunId);
