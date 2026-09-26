// File: AssigneeKind.cs
// The two assignee-rule shapes this component resolves against the real tenancy.Users/
// tenancy.TenantUserRoles/tenancy.Roles schema (data-model-specification.md). A "group" kind is
// deliberately NOT modeled: no group-membership table exists anywhere in the current schema, and
// fabricating one here would be exactly the kind of silent, undocumented schema extension
// data-engineer-agent.md's normalization discipline forbids. AssigneeRule.Parse rejects any
// prefix other than the two below with InvalidAssigneeRuleException, so an unsupported rule fails
// loudly at creation time rather than silently resolving to nobody.

namespace AgentPlatform.ApprovalsHitl.Domain.Enums;

/// <summary>The kind of principal an <see cref="ValueObjects.AssigneeRule"/> names.</summary>
public enum AssigneeKind
{
    /// <summary>Names one specific <c>tenancy.Users.UserId</c> directly.</summary>
    User = 0,

    /// <summary>Names every user holding a given <c>tenancy.Roles.Name</c> within the run's tenant.</summary>
    Role = 1,
}
