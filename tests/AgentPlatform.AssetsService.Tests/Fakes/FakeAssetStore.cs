// File: FakeAssetStore.cs
// In-memory IAssetStore test double - used only by pure unit tests (e.g. proving AssetWriterService
// checks assets.manage BEFORE ever touching the store, and proving AssetReaderService's own
// project-overrides-tenant lookup order); every Integration/ test uses the real EfAssetStore
// against the real database instead.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Entities;

/// <summary>In-memory <see cref="IAssetStore"/> double that returns canned rows and counts writes and deletes.</summary>
public sealed class FakeAssetStore : IAssetStore
{
    /// <summary>How many Upsert* calls have been made.</summary>
    public int UpsertCallCount { get; private set; }

    /// <summary>How many DeleteAsync calls have been made.</summary>
    public int DeleteCallCount { get; private set; }

    /// <summary>The createOnly flag of the most recent write (G11), so a test can prove Create* sends true and Upsert* sends false.</summary>
    public bool? LastCreateOnly { get; private set; }

    /// <summary>Used when <see cref="Rows"/> is empty - the simple, single-result case.</summary>
    public Asset? NextFindResult { get; set; }

    /// <summary>Keyed by (ProjectId, Name) for tests that need distinct project-level vs
    /// tenant-level rows in the same lookup sequence (the override test).</summary>
    public Dictionary<(Guid? ProjectId, string Name), Asset> Rows { get; } = new();

    /// <summary>Looks up by (projectId, name) in <see cref="Rows"/> when it has entries, otherwise returns <see cref="NextFindResult"/>.</summary>
    public Task<Asset?> FindAsync(Guid? projectId, string name)
    {
        if (Rows.Count > 0)
        {
            return Task.FromResult(Rows.TryGetValue((projectId, name), out var row) ? row : null);
        }

        return Task.FromResult(NextFindResult);
    }

    /// <summary>Counts the call and remembers the createOnly flag without storing anything.</summary>
    public Task UpsertTextAsync(Guid? projectId, string name, string value, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        return Task.CompletedTask;
    }

    /// <summary>The (value, isSecret) of the most recent secret-aware Text write (build-asset-secrets).</summary>
    public (string? Value, bool? IsSecret)? LastSecretAwareText { get; private set; }

    /// <summary>Counts the call and remembers the createOnly flag, value and secret flag without storing anything.</summary>
    public Task UpsertTextAsync(Guid? projectId, string name, string? value, bool? isSecret, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        LastSecretAwareText = (value, isSecret);
        return Task.CompletedTask;
    }

    /// <summary>Counts the call and remembers the createOnly flag without storing anything.</summary>
    public Task UpsertIntegerAsync(Guid? projectId, string name, long value, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        return Task.CompletedTask;
    }

    /// <summary>Counts the call and remembers the createOnly flag without storing anything.</summary>
    public Task UpsertBoolAsync(Guid? projectId, string name, bool value, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        return Task.CompletedTask;
    }

    /// <summary>Counts the call and remembers the createOnly flag without storing anything.</summary>
    public Task UpsertJsonAsync(Guid? projectId, string name, string jsonValue, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        return Task.CompletedTask;
    }

    /// <summary>Counts the call and remembers the createOnly flag without storing anything.</summary>
    public Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, string? credentialKind, DateTimeOffset now, bool createOnly = false) =>
        UpsertCredentialPointerAsync(projectId, name, targetType, scopeName, now, createOnly);

    /// <inheritdoc />
    public Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, DateTimeOffset now, bool createOnly = false)
    {
        UpsertCallCount++;
        LastCreateOnly = createOnly;
        return Task.CompletedTask;
    }

    /// <summary>Counts the delete without removing anything.</summary>
    public Task DeleteAsync(Guid? projectId, string name)
    {
        DeleteCallCount++;
        return Task.CompletedTask;
    }
}
