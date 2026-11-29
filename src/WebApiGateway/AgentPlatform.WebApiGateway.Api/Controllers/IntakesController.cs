// File: IntakesController.cs
// HTTP entry points of email intake (build-email-intake; threat model email-intake.md 5.6, controls EI-C03, EI-C37, EI-C39). No business logic here: every action calls
// IntakeService, and its exceptions become status codes (IntakeNotFoundException 404, IntakeValidationException 400 with codes, IntakeConflictException 409, IntakeRateLimitedException 429,
// IntakeForbiddenException 403). All routes are USER routes (a service principal is refused); the tenant and user come from the validated principal only; an
// unreachable project, a foreign intake and a missing intake return the same 404. Routes:
//   GET    api/v1/projects/{projectId}/intakes                                list (workflows.view)
//   POST   api/v1/projects/{projectId}/intakes                                create, Stopped (intake.manage + queues.manage or runs.start for the target), 201
//   GET    api/v1/projects/{projectId}/intakes/{intakeId}                     one intake with its last cycle (workflows.view)
//   PUT    api/v1/projects/{projectId}/intakes/{intakeId}                     update a Stopped or Paused intake (intake.manage)
//   DELETE api/v1/projects/{projectId}/intakes/{intakeId}                     delete a Stopped or Paused intake with no messages (intake.manage), 204
//   POST   api/v1/projects/{projectId}/intakes/{intakeId}/start               start (intake.manage; the connection must be Active)
//   POST   api/v1/projects/{projectId}/intakes/{intakeId}/stop                stop (intake.manage)
//   GET    api/v1/projects/{projectId}/intakes/{intakeId}/messages            recent messages: states, reason codes, sender domain, counts; never a subject or body
//   GET    api/v1/connections/{connectionId}/revisions/{revisionId}/mailbox-details   a revision's mailbox details (agents.view)
//   PUT    api/v1/connections/{connectionId}/draft/mailbox-details            save the Draft revision's details (connectors.manage)
//   POST   api/v1/connections/{connectionId}/mailbox-jobs                     request a Test, Discover or SendTest job { kind: "test" | "discover" | "sendTest" } (connectors.manage), 202;
//                                                                               sendTest (build-send-email-step) sends one fixed email to the SIGNED-IN user's own address (read from the user record, never from the
//                                                                               request); 409 with code and message CONNECTION_NOT_APPROVED, SEND_NOT_ENABLED or USER_EMAIL_MISSING
//   GET    api/v1/connections/{connectionId}/mailbox-jobs/{jobId}             poll a job (agents.view)

using AgentPlatform.EmailIntake.Application;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.Audit.AspNetCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The body of a mailbox job request.</summary>
/// <param name="Kind">test, discover or sendTest.</param>
public sealed record MailboxJobHttpRequest(string? Kind);

/// <summary>Email intake routes.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class IntakesController : ControllerBase
{
    private readonly IntakeService _intakes;

    /// <summary>Creates the controller.</summary>
    /// <param name="intakes">The intake service.</param>
    public IntakesController(IntakeService intakes) => _intakes = intakes;

    /// <summary>Lists a project's intakes.</summary>
    [HttpGet("api/v1/projects/{projectId:guid}/intakes")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> List(Guid projectId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.ListAsync(projectId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Creates an intake.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPost("api/v1/projects/{projectId:guid}/intakes")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageIntakes)]
    public Task<IActionResult> Create(Guid projectId, [FromBody] IntakeWriteRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var created = await _intakes.CreateAsync(projectId, request, cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/projects/{projectId}/intakes/{created.IntakeId}", created);
    });

    /// <summary>Reads an intake.</summary>
    [HttpGet("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> Get(Guid projectId, Guid intakeId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.GetAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Updates an intake.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPut("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageIntakes)]
    public Task<IActionResult> Update(Guid projectId, Guid intakeId, [FromBody] IntakeWriteRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.UpdateAsync(projectId, intakeId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Deletes an intake.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpDelete("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageIntakes)]
    public Task<IActionResult> Delete(Guid projectId, Guid intakeId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _intakes.DeleteAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Starts an intake.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPost("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}/start")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageIntakes)]
    public Task<IActionResult> Start(Guid projectId, Guid intakeId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.StartAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Stops an intake.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPost("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}/stop")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageIntakes)]
    public Task<IActionResult> Stop(Guid projectId, Guid intakeId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.StopAsync(projectId, intakeId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Lists an intake's recent messages.</summary>
    [HttpGet("api/v1/projects/{projectId:guid}/intakes/{intakeId:guid}/messages")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> Messages(Guid projectId, Guid intakeId, [FromQuery] string? state, [FromQuery] int? take, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.ListMessagesAsync(projectId, intakeId, state, take, cancellationToken).ConfigureAwait(false)));

    /// <summary>Reads a revision's mailbox details.</summary>
    [HttpGet("api/v1/connections/{connectionId:guid}/revisions/{revisionId:guid}/mailbox-details")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetMailboxDetails(Guid connectionId, Guid revisionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.GetDetailsAsync(connectionId, revisionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Saves the Draft revision's mailbox details.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPut("api/v1/connections/{connectionId:guid}/draft/mailbox-details")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> PutMailboxDetails(Guid connectionId, [FromBody] MailboxDetails request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.PutDraftDetailsAsync(connectionId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Requests a mailbox Test, Discover or SendTest job.</summary>
    [NotAudited("The email intake service writes its own audit record for this action (intake.* or connectors.* events, granted and denied); 401 and 403 are recorded by the request audit pipeline.")]
    [HttpPost("api/v1/connections/{connectionId:guid}/mailbox-jobs")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> RequestMailboxJob(Guid connectionId, [FromBody] MailboxJobHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var job = await _intakes.RequestJobAsync(connectionId, request?.Kind, cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connections/{connectionId}/mailbox-jobs/{job.JobId}", job);
    });

    /// <summary>Polls a mailbox job.</summary>
    [HttpGet("api/v1/connections/{connectionId:guid}/mailbox-jobs/{jobId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetMailboxJob(Guid connectionId, Guid jobId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _intakes.GetJobAsync(connectionId, jobId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Maps the service's exceptions to status codes.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: not found 404 (fixed text); validation 400 with code and field per problem; conflict 409, rate limited 429 and forbidden 403 with the code (429 and the send-test 409s also carry the plain sentence as extensions.message); nothing else is caught.</remarks>
    private async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (IntakeNotFoundException)
        {
            return NotFound(new ProblemDetails { Status = 404, Title = "Not found." });
        }
        catch (IntakeValidationException ex)
        {
            var errors = ex.Problems.GroupBy(p => p.Field).ToDictionary(g => g.Key, g => g.Select(p => p.Code).ToArray());
            return ValidationProblem(new ValidationProblemDetails(errors) { Status = 400, Title = "The request is not valid." });
        }
        catch (IntakeConflictException ex)
        {
            var conflict = new ProblemDetails { Status = 409, Title = "Conflict.", Detail = ex.Code };
            conflict.Extensions["code"] = ex.Code; // build-project-connections: PROJECT_NOT_LINKED (and every conflict) also carries the stable code member
            if (SendTestText.For(ex.Code) is { } sentence && ex.Code is SendTestCodes.ConnectionNotApproved or SendTestCodes.SendNotEnabled or SendTestCodes.UserEmailMissing)
            {
                conflict.Extensions["message"] = sentence; // build-send-email-step: the plain sentence of a refused "Send a test email to me"
            }

            return Conflict(conflict);
        }
        catch (IntakeRateLimitedException ex)
        {
            var limited = new ProblemDetails { Status = 429, Title = "Too many requests.", Detail = ex.Code };
            limited.Extensions["code"] = ex.Code; // build-send-email-step (F8): a test email is already open for the connection
            if (SendTestText.For(ex.Code) is { } sentence)
            {
                limited.Extensions["message"] = sentence;
            }

            return StatusCode(429, limited);
        }
        catch (IntakeForbiddenException ex)
        {
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Forbidden.", Detail = ex.Code });
        }
    }
}
