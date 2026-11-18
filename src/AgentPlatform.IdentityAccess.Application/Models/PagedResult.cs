// File: PagedResult.cs
// One page of rows plus the total across all pages, returned by the identity-access list readers that page in the
// database query itself (build-console-pagination). Plain DTO, no behavior.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>One page of a list and the total number of rows matching the same filter.</summary>
/// <typeparam name="T">The row type.</typeparam>
/// <param name="Items">The rows of the requested page.</param>
/// <param name="TotalCount">How many rows match across all pages.</param>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount);
