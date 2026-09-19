// File: TenantFilterMissingException.cs
// Thrown by the startup-time validation check (TenantQueryFilterExtensions.ValidateTenantFiltersApplied,
// Infrastructure layer) when it finds an entity type implementing IHasTenant with no global query
// filter attached to it in the built EF Core model. This is the mechanism that makes the
// isolation guarantee "enforceable, not just documented" per this chunk's Deliverables - a
// service that adds a new IHasTenant entity but forgets to route it through ApplyTenantFilters
// (or that clears the filter in its own OnModelCreating after calling ApplyTenantFilters) fails
// to start, rather than silently shipping a cross-tenant data leak.

namespace AgentPlatform.MultiTenancy.Domain.Exceptions;

/// <summary>
/// Thrown at startup when one or more entity types implementing <c>IHasTenant</c> do not have
/// the tenant global query filter applied in the DbContext's built model.
/// </summary>
public sealed class TenantFilterMissingException : Exception
{
    /// <summary>The full CLR type names of the offending entity types, for the operator to fix.</summary>
    public IReadOnlyCollection<string> UnfilteredEntityTypeNames { get; }

    /// <summary>
    /// Creates the exception listing every entity type found without a tenant filter.
    /// </summary>
    /// <param name="unfilteredEntityTypeNames">One or more CLR type names implementing
    /// <c>IHasTenant</c> that have no query filter attached. Must not be empty.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="unfilteredEntityTypeNames"/>
    /// is empty - this exception only makes sense when there is at least one offender to report.</exception>
    public TenantFilterMissingException(IReadOnlyCollection<string> unfilteredEntityTypeNames)
        : base(BuildMessage(unfilteredEntityTypeNames))
    {
        UnfilteredEntityTypeNames = unfilteredEntityTypeNames;
    }

    /// <summary>
    /// Builds the exception message enumerating every offending entity type.
    /// </summary>
    /// <param name="unfilteredEntityTypeNames">The offending type names.</param>
    /// <returns>A human-readable message naming every type missing its tenant filter.</returns>
    /// <exception cref="ArgumentException">Thrown when the collection is empty.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Guard against being constructed with no offenders - that would produce a confusing
    ///    "the following entities are missing a filter: (nothing)" message.
    /// 2. Join the type names into a single readable, comma-separated line.
    /// </remarks>
    private static string BuildMessage(IReadOnlyCollection<string> unfilteredEntityTypeNames)
    {
        if (unfilteredEntityTypeNames.Count == 0)
        {
            throw new ArgumentException(
                "TenantFilterMissingException requires at least one offending entity type.",
                nameof(unfilteredEntityTypeNames));
        }

        return "The following entity types implement IHasTenant but have no tenant query " +
               "filter applied - call TenantQueryFilterExtensions.ApplyTenantFilters in " +
               "OnModelCreating before any other configuration that could clear it: " +
               string.Join(", ", unfilteredEntityTypeNames);
    }
}
