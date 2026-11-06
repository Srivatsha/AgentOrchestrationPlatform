// File: QueueProjectNotFoundException.cs
// Thrown by CreateQueueAsync when the supplied ProjectId does not resolve to a project in the
// caller's own tenant (component-technical-specification.md §15's DIP rule: every service that
// stores a ProjectId validates it through the project reader). A genuinely missing id and another
// tenant's id raise this same exception with the same fixed message, which carries no id, so the
// two are indistinguishable to the caller - a foreign project id can never be used to probe existence.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a queue's <c>ProjectId</c> is not a project visible to the caller's tenant.</summary>
public sealed class QueueProjectNotFoundException : Exception
{
    /// <summary>Creates the exception. The message is fixed and deliberately omits the id.</summary>
    public QueueProjectNotFoundException()
        : base("The specified project was not found.")
    {
    }
}
