// File: SynchronizedSpanSink.cs
// Test support: a thread-safe collection for OpenTelemetry's in-memory exporter. The exporter appends finished spans from its own thread
// while a test reads them, and in this project other test classes emit spans through the same process-wide sources at the same time,
// so a plain List would throw "Collection was modified" when a test enumerated it. Snapshot() copies under the lock.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Collections;
using System.Diagnostics;

/// <summary>A lock-protected collection of finished spans.</summary>
public sealed class SynchronizedSpanSink : ICollection<Activity>
{
    private readonly List<Activity> _items = new();

    /// <summary>The number of spans collected so far.</summary>
    public int Count
    {
        get
        {
            lock (_items)
            {
                return _items.Count;
            }
        }
    }

    /// <summary>Always false.</summary>
    public bool IsReadOnly => false;

    /// <summary>Copies the spans collected so far.</summary>
    /// <returns>A snapshot that is safe to enumerate while the exporter keeps appending.</returns>
    public List<Activity> Snapshot()
    {
        lock (_items)
        {
            return _items.ToList();
        }
    }

    /// <summary>Adds a finished span.</summary>
    /// <param name="item">The span.</param>
    public void Add(Activity item)
    {
        lock (_items)
        {
            _items.Add(item);
        }
    }

    /// <summary>Removes every span.</summary>
    public void Clear()
    {
        lock (_items)
        {
            _items.Clear();
        }
    }

    /// <summary>Tests whether a span is collected.</summary>
    /// <param name="item">The span.</param>
    /// <returns>True when present.</returns>
    public bool Contains(Activity item) => Snapshot().Contains(item);

    /// <summary>Copies the spans to an array.</summary>
    /// <param name="array">The target array.</param>
    /// <param name="arrayIndex">The start index.</param>
    public void CopyTo(Activity[] array, int arrayIndex) => Snapshot().CopyTo(array, arrayIndex);

    /// <summary>Removes one span.</summary>
    /// <param name="item">The span.</param>
    /// <returns>True when it was removed.</returns>
    public bool Remove(Activity item)
    {
        lock (_items)
        {
            return _items.Remove(item);
        }
    }

    /// <summary>Enumerates a snapshot.</summary>
    /// <returns>The enumerator.</returns>
    public IEnumerator<Activity> GetEnumerator() => Snapshot().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
