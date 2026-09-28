// File: ResolveApprovalHttpRequestValidator.cs
// FluentValidation for ResolveApprovalHttpRequest, matching component-technical-specification.md
// §1's IApprovalClient.resolve doc comment exactly: "Validate a decision comment is present when
// decision === 'rejected'."

using AgentPlatform.WebApiGateway.Api.Contracts;
using FluentValidation;

namespace AgentPlatform.WebApiGateway.Api.Validation;

/// <summary>Validates <see cref="ResolveApprovalHttpRequest"/> before it reaches <c>ApprovalsController</c>.</summary>
public sealed class ResolveApprovalHttpRequestValidator : AbstractValidator<ResolveApprovalHttpRequest>
{
    /// <summary>
    /// Configures the validation rules.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Decision must be exactly "approved" or "rejected" (case-sensitive, matching §1's
    ///    IApprovalClient union type literally) - anything else is rejected here, not left to a
    ///    confusing downstream enum-parse failure.
    /// 2. When Decision is "rejected", Comment must be present and non-empty.
    /// </remarks>
    public ResolveApprovalHttpRequestValidator()
    {
        RuleFor(x => x.Decision)
            .Must(value => value is "approved" or "rejected")
            .WithMessage("Decision must be exactly 'approved' or 'rejected'.");

        RuleFor(x => x.Comment)
            .NotEmpty()
            .When(x => x.Decision == "rejected")
            .WithMessage("A comment is required when rejecting an approval task.");
    }
}
