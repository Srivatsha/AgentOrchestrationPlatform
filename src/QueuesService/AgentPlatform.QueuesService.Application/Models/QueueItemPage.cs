// File: QueueItemPage.cs
// One page of a queue's items plus the total number of items matching the same filter, so the
// Console can render page controls without a second round trip. Plain DTO, no behavior.

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>A page of <see cref="QueueItemSummary"/> rows with the total match count.</summary>
/// <param name="Items">The items on this page, newest first.</param>
/// <param name="TotalCount">How many items match the filter across all pages.</param>
/// <param name="Page">The zero-based page index that was served.</param>
/// <param name="PageSize">The page size that was applied.</param>
public sealed record QueueItemPage(IReadOnlyList<QueueItemSummary> Items, int TotalCount, int Page, int PageSize);
