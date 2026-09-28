// File: StartRunHttpRequestValidator.cs
// FluentValidation rejects a malformed StartRunHttpRequest before it reaches RunsController's
// action body (via automatic MVC validation-filter integration), per component-technical-
// specification.md §3's Security checklist: "Input validation (FluentValidation or equivalent)
// rejects malformed payloads before they reach application services."

using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using FluentValidation;

namespace AgentPlatform.WebApiGateway.Api.Validation;

/// <summary>Validates <see cref="StartRunHttpRequest"/> before it reaches <c>RunsController</c>.</summary>
public sealed class StartRunHttpRequestValidator : AbstractValidator<StartRunHttpRequest>
{
    /// <summary>
    /// Configures the validation rules.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. WorkflowId must be present and parse as a well-formed, non-empty GUID (WorkflowId.TryParse) -
    ///    a malformed id is rejected here, not left to throw a FormatException deep in Application.
    /// 2. InputPayloadJson must be present. It is passed through opaquely (never interpreted by
    ///    this component), so no further shape validation is possible or appropriate here.
    /// </remarks>
    public StartRunHttpRequestValidator()
    {
        RuleFor(x => x.WorkflowId)
            .NotEmpty()
            .Must(value => WorkflowId.TryParse(value, out _))
            .WithMessage("WorkflowId must be a well-formed, non-empty GUID.");

        RuleFor(x => x.InputPayloadJson)
            .NotNull()
            .WithMessage("InputPayloadJson is required (an empty JSON object '{}' is valid if the workflow takes no input).");
    }
}
