// File: FileTelemetrySpanExporter.cs
// A real, locally-runnable ITelemetryExporter: appends each span as one JSON line to a
// file. This is the concrete "console/file-based exporter" the chunk brief calls for in
// lieu of an unreachable SaaS backend (no App Insights/Grafana/Arize/Phoenix instance is
// available in this environment). The same class is instantiated twice by
// ObservabilityServiceCollectionExtensions - once pointed at a "general traces" file
// (standing in for App Insights/Grafana/Tempo) and once at an "LLM spans" file (standing
// in for Arize/Phoenix) - proving the swap is a registration/config choice, not a code
// change, per this chunk's "Do not hardcode Arize" rule. Uses File I/O, never
// Console.Write/Console.WriteLine, per the solution-wide Logging convention.

using System.Text.Json;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// Exports spans as newline-delimited JSON, appended to a single file. Safe for
/// concurrent callers within one process (writes are serialized by an internal lock).
/// </summary>
public sealed class FileTelemetrySpanExporter : ITelemetryExporter
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };

    private readonly string _filePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Creates the exporter, ensuring the destination file's directory exists.
    /// </summary>
    /// <param name="filePath">Path of the JSON-lines file to append spans to.</param>
    public FileTelemetrySpanExporter(string filePath)
    {
        _filePath = filePath;
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    /// <summary>
    /// One sentence: appends <paramref name="span"/> to this exporter's file as one JSON line.
    /// </summary>
    /// <param name="span">The span to export.</param>
    /// <param name="cancellationToken">Cancellation for the file write.</param>
    /// <returns>A task that completes once the line has been written.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Serialize the span to a single-line JSON string.
    /// 2. Take an in-process write lock, so concurrent fire-and-forget exports
    ///    from FireAndForgetDispatcher don't interleave partial writes.
    /// 3. Append the line (plus a newline) to the configured file, creating it
    ///    on first write.
    /// </remarks>
    public async Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
    {
        var line = JsonSerializer.Serialize(span, SerializerOptions);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(_filePath, line + Environment.NewLine, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
