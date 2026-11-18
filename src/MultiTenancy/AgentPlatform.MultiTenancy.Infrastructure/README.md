# AgentPlatform.MultiTenancy

Cross-cutting tenant resolution and data isolation, shared by every service in the platform.
This is a library (`AgentPlatform.MultiTenancy.Domain` / `.Application` / `.Infrastructure`) that
each service references and wires into its own host - it is **not** a service with its own
database calls beyond reading `tenancy.TenantQuotas`.

## Resolution strategy order (fixed, not left implicit)

`AddMultiTenancy(...)` registers exactly one strategy today, in this order:

1. **Claim-based** (`ClaimBasedTenantResolutionStrategy`) - reads the `tenant_id` claim off the
   authenticated `HttpContext.User`. Never trusts a request parameter, header, or query string -
   tenant identity comes only from a validated claim.

A consuming service may append further strategies (subdomain-based, header-based, etc.) via
`services.AddTenantResolutionStrategy<TStrategy>()`. Each call **appends** to the end of the
pipeline - a later registration is only ever consulted after every earlier one has returned
`null`. There is no way for a consuming service to move a later strategy ahead of the claim-based
one at runtime; the order is fixed at the DI registration call sites, which is itself the
documentation of the order (this file is the human-readable copy of that same fact).

`TenantResolutionMiddleware` tries each registered strategy in that order and uses the first
non-null result. **If every strategy returns null, the request is rejected outright (401) - there
is no default tenant, ever.** The ambient `ITenantContextAccessor.Current` is left unset in that
case; reading it throws `TenantContextNotSetException` rather than returning a fallback value.

## Wiring a consuming service - three required steps

### 1. Service registration (`Program.cs` / composition root)

```csharp
builder.Services.AddMultiTenancy(tenancyConnectionString);
// ...
app.UseAuthentication();
app.UseTenantResolution(); // after authentication - the claim strategy needs HttpContext.User
```

### 2. Your `DbContext` - the filter itself

```csharp
public sealed class MyDbContext : DbContext, IHasTenantContextAccessor
{
    private readonly ITenantContextAccessor _accessor;

    public MyDbContext(DbContextOptions<MyDbContext> options, ITenantContextAccessor accessor)
        : base(options) => _accessor = accessor;

    public ITenantContextAccessor TenantContextAccessor => _accessor;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // ... your Entity<T>() configuration ...
        modelBuilder.ApplyTenantFilters(_accessor);
    }
}
```

### 3. Your `DbContext` registration - the required companion to step 2

```csharp
builder.Services.AddDbContext<MyDbContext>(options => options
    .UseSqlServer(connectionString)
    .UseTenantAwareModelCaching()); // REQUIRED alongside ApplyTenantFilters - see below
```

**Do not skip step 3.** `ApplyTenantFilters` alone is not sufficient for correct behavior in a
process serving more than one tenant. EF Core caches a `DbContext`'s compiled model - including
the query filter - once per `DbContext` type, and evaluates a filter's captured closure only the
first time a given entity type's query shape compiles, baking the result in as a literal SQL
constant from then on. Because `ApplyTenantFilters` is a shared library extension method, not
code written inside your own `DbContext` class, its filter closes over the accessor as an
ordinary captured object rather than the one shape EF Core natively re-evaluates per instance (a
closure rooted at `this`, the `DbContext` instance itself - see
[EF Core's own multi-tenancy guidance](https://learn.microsoft.com/ef/core/miscellaneous/multitenancy)).
`UseTenantAwareModelCaching()` installs `TenantAwareModelCacheKeyFactory`, which folds the
current tenant into EF Core's model cache key, so a different tenant forces a fresh model build
(and a correctly re-evaluated filter) instead of reusing whichever tenant's request happened to
compile the model first. This was not a hypothetical concern: it is exactly the bug this
package's own isolation test caught, with an empty result set, against a real SQL Server
database, before this fix existed. The cost is one model rebuild per **distinct tenant** ever
seen by the process, not per request - bounded by tenant count and amortized across every future
request from that tenant.

## Startup enforcement (this is what makes isolation a guarantee, not a convention)

Call `dbContext.Model.ValidateTenantFiltersApplied()` once at host startup (after the app is
built, before it accepts traffic). It throws `TenantFilterMissingException`, naming every
offending type, if any entity implementing `IHasTenant` has no query filter attached - whether
because `ApplyTenantFilters` was never called, or a later `OnModelCreating` step cleared it.

## Bypassing isolation - `IgnoreQueryFilters()`

Cross-tenant access is sometimes legitimate (an admin report, a support tool). It must always go
through an explicit `.IgnoreQueryFilters()` call, and every such call site must carry a
`// TENANT-ISOLATION-OVERRIDE: <reason>` comment on the same or immediately preceding line. This
convention is what keeps every bypass grep-able platform-wide
(`grep -rn "IgnoreQueryFilters("`) and reviewable in a PR diff - a full Roslyn analyzer was judged
out of scope for this chunk's time budget; this package's own test suite includes a test that
enforces the convention across the repository's source, which any consuming service can adopt as
a template for its own CI.

## Quota checks

`ITenantQuotaService` reads `tenancy.TenantQuotas` for a tenant's configured limits
(`MaxActiveRuns`, `MaxTokensPerDay`, `MaxCredentialLeasesPerHour`) and evaluates a
caller-supplied current-usage figure against them. This package does not count usage itself - it
has no visibility into `execution.RunHistory`, `observability.CostLedger`, or the Credential
Broker's lease ledger; callers own counting their own usage and pass it in.
