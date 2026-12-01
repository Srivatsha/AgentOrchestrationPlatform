// File: BindingParseCache.cs
// A short-lived cache of parsed JSON documents for ONE binding resolution (one node's property resolution, one Calculate step, one bulk queue step). Without it
// BindingResolver parsed a node output's whole JSON once per reference (a Calculate step with 64 references to one output parsed it 64 times) and never disposed the documents.
//
// REPLAY SAFETY: the cache is a pure memo of "parse this exact text". It is created by the top-level resolution call, passed down by argument, and disposed when that call returns.
// There is no static or shared state, so two orchestrations (or the first execution and a replay of one) can never see each other's entries, and a hit returns exactly what a fresh
// parse of the same text would. Nothing here reads a clock, a random source or I/O. A value is read out of a cached document (as text or a clone) BEFORE the cache is disposed.
//
// KEYS: the root text of an output, asset or input is keyed by string REFERENCE (the scope hands out the same string instance for the same node, so the lookup costs nothing
// even for a 256 KB output); a JSON string walked into ("body": "{...}") is keyed by its content. A different instance with equal text is just a miss and is parsed again: always correct.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>Parses each distinct JSON text once for the duration of one resolution and disposes every document when the resolution ends.</summary>
public sealed class BindingParseCache : IDisposable
{
    private readonly Dictionary<string, JsonDocument> _byReference = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, JsonDocument> _byContent = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Test seam: called with every cache as it is created on this thread, so a test can observe a cache the resolver owns privately. Null in production.</summary>
    [ThreadStatic]
    internal static Action<BindingParseCache>? OnCreatedForTests;

    /// <summary>Creates an empty cache (and tells the test seam, when one is set).</summary>
    public BindingParseCache() => OnCreatedForTests?.Invoke(this);

    /// <summary>How many documents are held right now (for tests).</summary>
    public int DocumentCount => _byReference.Count + _byContent.Count;

    /// <summary>How many real parses this cache has performed (for tests and measurement).</summary>
    public int ParseCount { get; private set; }

    /// <summary>Parses a root text (a node output, asset value or input payload), or returns the document already parsed from this same string instance.</summary>
    /// <param name="json">The root JSON text (may be plain text that is not JSON).</param>
    /// <returns>The root element; valid until the cache is disposed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Look the string instance up; a hit returns the stored document's root.
    /// 2. Parse it; text that is not JSON is wrapped as one JSON string (so a plain-text output can still be referenced as a whole), exactly as before.
    /// 3. Store and return it.
    /// </remarks>
    public JsonElement ParseRoot(string json)
    {
        ThrowIfDisposed();
        if (_byReference.TryGetValue(json, out var cached))
        {
            return cached.RootElement;
        }

        JsonDocument document;
        ParseCount++;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            document = JsonDocument.Parse(JsonSerializer.Serialize(json));
        }

        _byReference[json] = document;
        return document.RootElement;
    }

    /// <summary>Parses a JSON text found INSIDE a string value, or returns the document already parsed from equal text. Throws <see cref="JsonException"/> when it is not JSON (the caller reports it).</summary>
    /// <param name="json">The text to parse.</param>
    /// <returns>The root element; valid until the cache is disposed.</returns>
    public JsonElement ParseContent(string json)
    {
        ThrowIfDisposed();
        if (_byContent.TryGetValue(json, out var cached))
        {
            return cached.RootElement;
        }

        ParseCount++;
        var document = JsonDocument.Parse(json);
        _byContent[json] = document;
        return document.RootElement;
    }

    /// <summary>Disposes every document the cache holds. Safe to call twice.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var document in _byReference.Values)
        {
            document.Dispose();
        }

        foreach (var document in _byContent.Values)
        {
            document.Dispose();
        }

        _byReference.Clear();
        _byContent.Clear();
    }

    /// <summary>Refuses use after disposal, so a stale element can never be read from a cache that was already closed.</summary>
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
