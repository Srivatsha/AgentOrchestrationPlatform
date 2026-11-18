// File: PagedResponse.cs
// The one page envelope the Gateway's growing lists return (build-console-pagination): { items, totalCount, page,
// pageSize }, the same shape the queue items API uses. The page itself is cut INSIDE each component's data query
// (OFFSET/FETCH or Skip/Take after the access filter, with a count over the same filter); controllers only normalise the
// page parameters here, pass them down, and wrap the returned rows and total in this envelope. A request with no page
// parameters gets the first page at the default size; the page size is capped at MaxPageSize.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One page of a list plus the total across all pages.</summary>
/// <typeparam name="T">The item type.</typeparam>
/// <param name="Items">The rows of this page.</param>
/// <param name="TotalCount">How many rows match across all pages (after access filtering).</param>
/// <param name="Page">The 1-based page number actually returned.</param>
/// <param name="PageSize">The page size actually used (1 to 100).</param>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

/// <summary>Normalises page parameters and builds <see cref="PagedResponse{T}"/> envelopes.</summary>
public static class PagedResponse
{
    /// <summary>The page size used when the caller sends none.</summary>
    public const int DefaultPageSize = 25;

    /// <summary>The largest page size a caller may ask for.</summary>
    public const int MaxPageSize = 100;

    /// <summary>Turns the raw query parameters into a valid page number and size.</summary>
    /// <param name="page">The requested 1-based page (null or below 1 means 1).</param>
    /// <param name="pageSize">The requested size (null or below 1 means the default; above 100 is capped).</param>
    /// <returns>The page number (at least 1) and the size (1 to 100).</returns>
    public static (int Page, int PageSize) Normalize(int? page, int? pageSize)
    {
        var size = pageSize is null or < 1 ? DefaultPageSize : Math.Min(pageSize.Value, MaxPageSize);
        var number = page is null or < 1 ? 1 : page.Value;
        return (number, size);
    }

    /// <summary>Wraps rows a data query already cut into the envelope.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The rows of the requested page.</param>
    /// <param name="totalCount">The total matching the same filter.</param>
    /// <param name="page">The normalised page.</param>
    /// <param name="pageSize">The normalised size.</param>
    /// <returns>The envelope.</returns>
    public static PagedResponse<T> From<T>(IReadOnlyList<T> items, int totalCount, int page, int pageSize) => new(items, totalCount, page, pageSize);
}
