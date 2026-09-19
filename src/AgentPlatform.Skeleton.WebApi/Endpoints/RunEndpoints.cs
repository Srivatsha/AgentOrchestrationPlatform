// File: RunEndpoints.cs
// The minimal API endpoint mappings for starting and reading workflow runs. Kept
// as its own extension method (rather than inline in Program.cs) so Program.cs
// stays a pure composition root - this file is where HTTP <-> Application.Dtos
// mapping happens, per the Project structure convention's Contracts/ boundary rule
// ("a Domain entity is never serialized directly over the wire" - here, not even
// an Application Dto is; every response is its own Contracts/ record).

using System.Threading;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Exceptions;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.WebApi.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentPlatform.Skeleton.WebApi.Endpoints;

/// <summary>Maps the walking skeleton's two HTTP endpoints: start a run, and read a run's status.</summary>
public static class RunEndpoints
{
    /// <summary>
    /// Registers <c>POST /api/v1/runs</c> and <c>GET /api/v1/runs/{runId}</c> on the given route builder.
    /// </summary>
    /// <param name="app">The endpoint route builder (the <see cref="WebApplication"/> instance) to map routes onto.</param>
    /// <returns>The same <paramref name="app"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map POST /api/v1/runs: bind a StartRunHttpRequest, map it into
    ///    Application's StartRunRequest Dto, call IRunStarter, and map the result
    ///    back into a StartRunHttpResponse with a 202 Accepted status (a run is
    ///    inherently asynchronous - the caller polls status separately).
    /// 2. Map GET /api/v1/runs/{runId}: call IRunStatusReader, map its
    ///    RunStatusResult into a RunStatusHttpResponse, and return 404 with a
    ///    problem-details body when RunNotFoundException is thrown rather than
    ///    letting the exception surface as an unhandled 500.
    /// </remarks>
    public static IEndpointRouteBuilder MapRunEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/runs", async (StartRunHttpRequest request, IRunStarter runStarter, CancellationToken cancellationToken) =>
        {
            var result = await runStarter.StartRunAsync(
                new StartRunRequest(request.WorkflowId, request.InputPayloadJson),
                cancellationToken);

            return Results.Accepted($"/api/v1/runs/{result.RunId}", new StartRunHttpResponse(result.RunId));
        })
        .WithName("StartRun")
        .WithOpenApi();

        app.MapGet("/api/v1/runs/{runId}", async (string runId, IRunStatusReader runStatusReader, CancellationToken cancellationToken) =>
        {
            try
            {
                var status = await runStatusReader.GetRunStatusAsync(runId, cancellationToken);
                var response = new RunStatusHttpResponse(
                    status.RunId,
                    status.Status.ToString(),
                    status.CurrentNodeId,
                    status.OutputPayloadJson,
                    status.LastUpdatedAtUtc);

                return Results.Ok(response);
            }
            catch (RunNotFoundException)
            {
                return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: $"Run '{runId}' was not found.");
            }
        })
        .WithName("GetRunStatus")
        .WithOpenApi();

        return app;
    }
}
