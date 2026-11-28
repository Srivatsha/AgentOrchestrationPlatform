// File: TablePreviewOptions.cs
// Component: WebApiGateway.Application (build-tabular-file-reading, slice T3b; threat note control TF-C23).
// Purpose: the limits of the Studio table preview route (POST /api/v1/projects/{projectId}/table-preview). Every value has a PLATFORM maximum that the
// configuration section "TablePreview" can only LOWER (minimum 1), never raise: a deployment cannot weaken the controls the Security Engineer set.
// Platform limits: request body 17 MiB, file part 16 MiB, options part 16 KiB, parse deadline 15 s, gate wait 5 s, 20 previews per user and 60 per tenant
// per minute, 256 KiB of shaped output (the same cap as the step), 20 rows and 1,000 characters per value in the response.
namespace AgentPlatform.WebApiGateway.Application.TablePreview;

/// <summary>The preview route's limits (the configuration can only lower the platform maxima).</summary>
public sealed class TablePreviewOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "TablePreview";

    /// <summary>The request body limit of the route in bytes (17 MiB: the file, the options and the multipart framing).</summary>
    public const long MaxBodyBytes = 17L * 1024 * 1024;

    /// <summary>The largest file part in bytes (16 MiB, the artifact size cap).</summary>
    public const int MaxFileBytes = 16 * 1024 * 1024;

    /// <summary>The largest options part in bytes (16 KiB).</summary>
    public const int MaxOptionsBytes = 16 * 1024;

    /// <summary>Platform maximum of the parse deadline in seconds.</summary>
    public const int PlatformMaxDeadlineSeconds = 15;

    /// <summary>Platform maximum of the wait for the one-at-a-time gate in seconds.</summary>
    public const int PlatformMaxGateWaitSeconds = 5;

    /// <summary>Platform maximum of previews per user per minute.</summary>
    public const int PlatformMaxPerUserPerMinute = 20;

    /// <summary>Platform maximum of previews per tenant per minute.</summary>
    public const int PlatformMaxPerTenantPerMinute = 60;

    /// <summary>Platform maximum of the time the body upload may take, in seconds (the gate is held while the body is read).</summary>
    public const int PlatformMaxUploadSeconds = 30;

    /// <summary>The rows returned to the caller.</summary>
    public const int ResponseRows = 20;

    /// <summary>The longest string value in the response, in characters.</summary>
    public const int ResponseValueChars = 1000;

    /// <summary>Parse deadline in seconds (1 to 15).</summary>
    public int DeadlineSeconds { get; set; } = PlatformMaxDeadlineSeconds;

    /// <summary>Gate wait in seconds (1 to 5).</summary>
    public int GateWaitSeconds { get; set; } = PlatformMaxGateWaitSeconds;

    /// <summary>Previews per user per minute (1 to 20).</summary>
    public int PerUserPerMinute { get; set; } = PlatformMaxPerUserPerMinute;

    /// <summary>Previews per tenant per minute (1 to 60).</summary>
    public int PerTenantPerMinute { get; set; } = PlatformMaxPerTenantPerMinute;

    /// <summary>Upload time in seconds (1 to 30).</summary>
    public int UploadSeconds { get; set; } = PlatformMaxUploadSeconds;

    /// <summary>Shaped output cap in bytes (1 to 256 KiB).</summary>
    public int MaxOutputBytes { get; set; } = 256 * 1024;

    /// <summary>Clamps a configured value to 1..platformMax.</summary>
    /// <param name="value">The configured value.</param>
    /// <param name="platformMax">The platform maximum.</param>
    /// <returns>A value from 1 to the platform maximum.</returns>
    public static int Lower(int value, int platformMax) => Math.Max(1, Math.Min(value, platformMax));

    /// <summary>Gets the effective parse deadline.</summary>
    /// <returns>The deadline.</returns>
    public TimeSpan EffectiveDeadline() => TimeSpan.FromSeconds(Lower(DeadlineSeconds, PlatformMaxDeadlineSeconds));

    /// <summary>Gets the effective gate wait.</summary>
    /// <returns>The wait.</returns>
    public TimeSpan EffectiveGateWait() => TimeSpan.FromSeconds(Lower(GateWaitSeconds, PlatformMaxGateWaitSeconds));

    /// <summary>Gets the effective upload time.</summary>
    /// <returns>The time.</returns>
    public TimeSpan EffectiveUpload() => TimeSpan.FromSeconds(Lower(UploadSeconds, PlatformMaxUploadSeconds));
}
