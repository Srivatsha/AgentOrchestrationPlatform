// File: TenantQueryFilterExtensions.cs
// The EF Core model-building extension every consuming service's DbContext calls in one line,
// per this chunk's Deliverables. It lives in Infrastructure/Persistence (not Application) even
// though component-technical-specification.md §12 shows its signature in the "Core contracts"
// block alongside the port interfaces - ModelBuilder/IModel are EF Core model-building types,
// and per the Project structure convention, "DbContext, EF Core configurations" is exactly
// Infrastructure/Persistence's job; keeping it out of Application keeps that layer's only
// package dependency on ASP.NET Core's HttpContext (for ITenantResolutionStrategy), not EF Core.
//
// Two independent operations live here, deliberately kept separate:
//   ApplyTenantFilters          - attaches the filter to every IHasTenant entity it finds.
//   ValidateTenantFiltersApplied - independently re-checks the built model and fails fast if
//                                  any IHasTenant entity is missing one, even if a consuming
//                                  service's own OnModelCreating cleared it after the fact, or
//                                  never called ApplyTenantFilters for a newly added entity.
// The second is what makes the isolation guarantee "enforceable, not just documented" (this
// chunk's Deliverables) rather than a single call site a developer could forget or undo.

using System.Linq.Expressions;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.Interfaces;

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>Applied once at the EF Core model-building stage; adds a global filter to every
/// tenant-scoped entity.</summary>
public static class TenantQueryFilterExtensions
{
    /// <summary>
    /// Adds a global EF Core query filter (<c>e.TenantId == accessor.Current</c>) to every
    /// entity type in <paramref name="builder"/>'s model that implements <see cref="IHasTenant"/>.
    /// </summary>
    /// <param name="builder">The <see cref="ModelBuilder"/> passed to the consuming DbContext's
    /// <c>OnModelCreating</c>. Call this after every entity's own <c>Entity&lt;T&gt;()</c>
    /// configuration has been applied, so there is a query filter to protect.</param>
    /// <param name="accessor">The tenant context accessor whose <c>Current</c> value the filter
    /// closes over. Because EF Core re-evaluates the filter expression per query (it is compiled
    /// once but reads <c>accessor.Current</c> at execution time through the captured instance),
    /// a single filter expression correctly scopes every query issued during the accessor's
    /// lifetime, not just the value present at model-building time.</param>
    /// <remarks>
    /// Steps:
    /// 1. For every entity type implementing IHasTenant, add a global
    ///    query filter: e.Property(x => x.TenantId) == accessor.Current.
    /// 2. This filter applies to every LINQ query automatically -
    ///    cross-tenant access requires an explicit, reviewed
    ///    IgnoreQueryFilters() call, making it a visible exception in
    ///    code review rather than a silent possibility.
    /// 3. The filter is built as an untyped LambdaExpression via reflection (Expression.Property/
    ///    Expression.Equal) because the set of IHasTenant entity types is not known at compile
    ///    time to this shared library - EntityTypeBuilder.HasQueryFilter(LambdaExpression) is the
    ///    non-generic overload EF Core provides for exactly this cross-cutting scenario.
    /// </remarks>
    public static void ApplyTenantFilters(this ModelBuilder builder, ITenantContextAccessor accessor)
    {
        var accessorConstant = Expression.Constant(accessor);
        var currentTenantProperty = typeof(ITenantContextAccessor).GetProperty(nameof(ITenantContextAccessor.Current))!;

        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            if (!typeof(IHasTenant).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var entityTenantId = Expression.Property(parameter, nameof(IHasTenant.TenantId));
            var currentTenantId = Expression.Property(accessorConstant, currentTenantProperty);
            var filterBody = Expression.Equal(entityTenantId, currentTenantId);
            var filterLambda = Expression.Lambda(filterBody, parameter);

            builder.Entity(entityType.ClrType).HasQueryFilter(filterLambda);
        }
    }

    /// <summary>
    /// Fails fast if any entity type implementing <see cref="IHasTenant"/> in the given built
    /// model has no query filter attached.
    /// </summary>
    /// <param name="model">A DbContext's built model, typically read from
    /// <c>dbContext.Model</c> at application startup (after the host has been built, before it
    /// starts accepting traffic).</param>
    /// <exception cref="TenantFilterMissingException">Thrown listing every offending entity type
    /// when at least one <see cref="IHasTenant"/> entity has no query filter.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Enumerate every entity type in the model.
    /// 2. For each one implementing IHasTenant, check GetQueryFilter() is non-null.
    /// 3. Collect every offender and throw one exception naming all of them, rather than
    ///    failing on the first - so a consuming service sees every gap in one startup failure
    ///    instead of fixing them one crash at a time.
    /// </remarks>
    public static void ValidateTenantFiltersApplied(this IModel model)
    {
        var unfiltered = new List<string>();

        foreach (var entityType in model.GetEntityTypes())
        {
            if (!typeof(IHasTenant).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            if (entityType.GetQueryFilter() is null)
            {
                unfiltered.Add(entityType.ClrType.FullName ?? entityType.ClrType.Name);
            }
        }

        if (unfiltered.Count > 0)
        {
            throw new TenantFilterMissingException(unfiltered);
        }
    }
}
