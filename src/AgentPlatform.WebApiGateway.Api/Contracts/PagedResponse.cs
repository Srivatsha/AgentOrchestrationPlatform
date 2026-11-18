// File: PagedResponse.cs
// The one page envelope the Gateway's growing lists return (build-console-pagination): { items, totalCount, page,
// pageSize }, the same shape the queue items API uses. Controllers apply access filtering first, order by a stable key,
// then call PagedResponse.Of so the total never counts rows the caller cannot see. A request with no page parameters gets
// the first page at the default size; the page size is capped at MaxPageSize.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One page of a list plus the total across all pages.</summary>
/// <typeparam name="T">The item type.</typeparam>
/// <param name="Items">The rows of this page.</param>
/// <param name="TotalCount">How many rows match across all pages (after access filtering).</param>
/// <param name="Page">The 1-based page number actually returned.</param>
/// <param name="PageSize">The page size actually used (1 to 100).</param>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

/// <summary>Builds <see cref="PagedResponse{T}"/> pages and normalises page parameters.</summary>
public static class PagedResponse
{
    /// <summary>The page size used when the caller sends none.</summary>
    public const int DefaultPageSize = 25;

    /// <summary>The largest page size a caller may ask for.</summary>
    public const int MaxPageSize = 100;

    /// <summary>Cuts one page out of an already filtered and ordered list.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="source">The full filtered, ordered list.</param>
    /// <param name="page">The requested 1-based page (null or below 1 means 1).</param>
    /// <param name="pageSize">The requested size (null or below 1 means the default; above 100 is capped).</param>
    /// <returns>The page; a page past the end is empty but still reports the total.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Normalise the size to 1..100 (default 25) and the page to at least 1.
    /// 2. Skip the earlier pages and take one page of rows; the total is the whole source count.
    /// </remarks>
    public static PagedResponse<T> Of<T>(IReadOnlyList<T> source, int? page, int? pageSize)
    {
        var size = pageSize is null or < 1 ? DefaultPageSize : Math.Min(pageSize.Value, MaxPageSize);
        var number = page is null or < 1 ? 1 : page.Value;
        var items = source.Skip((long)(number - 1) * size > int.MaxValue ? int.MaxValue : (number - 1) * size).Take(size).ToList();
        return new PagedResponse<T>(items, source.Count, number, size);
    }
}
