// File: BrowserLimits.cs
// Platform maxima and defaults of the Browser engine (threat model BE-C42, BE-C44). Operator options can only LOWER a maximum; the effective value is computed by
// BrowserEngineOptions. Constants only.

namespace AgentPlatform.BrowserEngine.Domain;

/// <summary>Limits of the Browser engine.</summary>
public static class BrowserLimits
{
    /// <summary>The renderer JavaScript heap cap in megabytes (BE-C44); the platform maximum and the default. The operator can only lower it.</summary>
    public const int MaxRendererHeapMegabytes = 768;

    /// <summary>The lowest renderer heap cap an operator may set, in megabytes.</summary>
    public const int MinRendererHeapMegabytes = 64;

    /// <summary>The most records extract_table returns before the result is cut (the platform's 1,000-record cap).</summary>
    public const int MaxRecords = 1000;

    /// <summary>The most table pages extract_table follows.</summary>
    public const int MaxTablePages = 50;

    /// <summary>The most cells (values read from the page, before the column filter) one extract_table call reads; a grid or table that needs more is cut and marked truncated with reason cells.</summary>
    public const int MaxCellsPerCall = 100_000;

    /// <summary>The most scroll steps extract_table takes through a virtualized grid in one call; at the cap the result is marked truncated with reason scrolls.</summary>
    public const int MaxGridScrollSteps = 400;

    /// <summary>The most columns (header cells and cells of a row) extract_table reads; wider grids lose the columns beyond it and the result is marked truncated with reason columns.</summary>
    public const int MaxGridColumns = 200;

    /// <summary>The most characters one grid cell or header value keeps.</summary>
    public const int MaxGridCellCharacters = 1000;

    /// <summary>The most characters one text value returns before it is cut (and marked truncated).</summary>
    public const int MaxTextCharacters = 32_768;

    /// <summary>The platform maximum of one operation's time budget, in seconds.</summary>
    public const int MaxOperationTimeoutSeconds = 120;

    /// <summary>The default time budget of one operation, in seconds.</summary>
    public const int DefaultOperationTimeoutSeconds = 30;

    /// <summary>The default idle time of a session, in seconds.</summary>
    public const int DefaultIdleSeconds = 300;

    /// <summary>The maximum idle time of a session, in seconds.</summary>
    public const int MaxIdleSeconds = 1800;

    /// <summary>The default life of a session, in seconds.</summary>
    public const int DefaultLifetimeSeconds = 1800;

    /// <summary>The maximum life of a session, in seconds.</summary>
    public const int MaxLifetimeSeconds = 7200;

    /// <summary>The default concurrent sessions per Runner.</summary>
    public const int DefaultSessionsPerRunner = 4;

    /// <summary>The default concurrent sessions per tenant.</summary>
    public const int DefaultSessionsPerTenant = 2;

    /// <summary>The default concurrent sessions per run.</summary>
    public const int DefaultSessionsPerRun = 2;

    /// <summary>The default pages (tabs) one session may hold.</summary>
    public const int DefaultPagesPerSession = 10;

    /// <summary>The most bytes of a screenshot kept (16 MiB, the artifact limit).</summary>
    public const int MaxScreenshotBytes = 16 * 1024 * 1024;
}
