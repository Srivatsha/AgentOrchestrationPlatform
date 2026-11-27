// File: TabularFileReadingOptions.cs
// Configuration of the file.read_table node (build-tabular-file-reading, section "TabularFileReading"). Every value can only LOWER a platform maximum (SE-T14, TF-C14): a larger,
// zero or negative value is clamped, never honoured. The platform maxima are 2 concurrent reads per Runner process, a 30 second parse deadline, a 60 second wait for the gate,
// and the 256 KiB output cap of the tabular reader itself (which the reader enforces; the value here can only lower the cap the executor checks again after the read).

using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Configuration of table reading in the Runner. Values can only lower the platform maxima.</summary>
public sealed class TabularFileReadingOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "TabularFileReading";

    /// <summary>Platform maximum of concurrent table reads in one Runner process.</summary>
    public const int PlatformMaxConcurrentReads = 2;

    /// <summary>Platform maximum of the parse deadline in seconds.</summary>
    public const int PlatformMaxDeadlineSeconds = 30;

    /// <summary>Platform maximum of the wait for the concurrency gate in seconds.</summary>
    public const int PlatformMaxGateWaitSeconds = 60;

    /// <summary>Concurrent reads at most (1 to 2).</summary>
    public int MaxConcurrentReads { get; set; } = PlatformMaxConcurrentReads;

    /// <summary>Parse deadline in seconds (1 to 30).</summary>
    public int DeadlineSeconds { get; set; } = PlatformMaxDeadlineSeconds;

    /// <summary>Wait for the gate in seconds (1 to 60); an expired wait is FILE_UNAVAILABLE.</summary>
    public int GateWaitSeconds { get; set; } = PlatformMaxGateWaitSeconds;

    /// <summary>Output cap in bytes (1 to 256 KiB); the executor refuses an output over it with TABLE_TOO_LARGE.</summary>
    public int MaxOutputBytes { get; set; } = TableReadLimits.MaxOutputBytes;

    /// <summary>Gets the clamped concurrency bound.</summary>
    /// <returns>A value from 1 to the platform maximum.</returns>
    public int EffectiveConcurrentReads() => TableReadLimits.ClampLower(MaxConcurrentReads, PlatformMaxConcurrentReads);

    /// <summary>Gets the clamped parse deadline.</summary>
    /// <returns>A span from 1 second to the platform maximum.</returns>
    public TimeSpan EffectiveDeadline() => TimeSpan.FromSeconds(TableReadLimits.ClampLower(DeadlineSeconds, PlatformMaxDeadlineSeconds));

    /// <summary>Gets the clamped gate wait.</summary>
    /// <returns>A span from 1 second to the platform maximum.</returns>
    public TimeSpan EffectiveGateWait() => TimeSpan.FromSeconds(TableReadLimits.ClampLower(GateWaitSeconds, PlatformMaxGateWaitSeconds));

    /// <summary>Gets the clamped output cap in bytes.</summary>
    /// <returns>A value from 1 to the platform maximum.</returns>
    public int EffectiveMaxOutputBytes() => TableReadLimits.ClampLower(MaxOutputBytes, TableReadLimits.MaxOutputBytes);
}
