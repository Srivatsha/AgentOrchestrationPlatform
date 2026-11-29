// File: QueueDispatchOptions.cs
// The caps of queue dispatch (build-queue-dispatch, brief D3, threat note QD-C09/C10/C11/C16). Configuration section "QueueDispatch". Every cap is LOWER-ONLY: a value above the
// built-in default (or below 1) is refused by Validate at host start, so configuration can tighten a limit but never widen one past what the threat note reviewed.
//   MaxContentBytes      64 KiB   item content after re-serialisation
//   MaxItemsPerRun       500      items one run may add (counted in the table, over all queues)
//   MaxBacklog           10,000   New + InProgress items one queue may hold
//   MaxDispatchDepth     2        dispatch hops from the first dispatcher (QD-A05)
//   MaxReadItems         500      items one Read queue items call may return
//   MaxReadResponseBytes 256 KiB  one Read queue items answer

namespace AgentPlatform.QueuesService.Application.Dispatch;

/// <summary>The lower-only caps of queue dispatch.</summary>
public sealed class QueueDispatchOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "QueueDispatch";

    /// <summary>The built-in ceiling of <see cref="MaxContentBytes"/>.</summary>
    public const int ContentBytesCeiling = 64 * 1024;

    /// <summary>The built-in ceiling of <see cref="MaxItemsPerRun"/>.</summary>
    public const int ItemsPerRunCeiling = 500;

    /// <summary>The built-in ceiling of <see cref="MaxBacklog"/>.</summary>
    public const int BacklogCeiling = 10_000;

    /// <summary>The built-in ceiling of <see cref="MaxDispatchDepth"/>.</summary>
    public const int DispatchDepthCeiling = 2;

    /// <summary>The built-in ceiling of <see cref="MaxReadItems"/>.</summary>
    public const int ReadItemsCeiling = 500;

    /// <summary>The built-in ceiling of <see cref="MaxReadResponseBytes"/>.</summary>
    public const int ReadResponseBytesCeiling = 256 * 1024;

    /// <summary>Gets or sets the largest item content in UTF-8 bytes.</summary>
    public int MaxContentBytes { get; set; } = ContentBytesCeiling;

    /// <summary>Gets or sets the most items one run may add.</summary>
    public int MaxItemsPerRun { get; set; } = ItemsPerRunCeiling;

    /// <summary>Gets or sets the most New plus InProgress items one queue may hold.</summary>
    public int MaxBacklog { get; set; } = BacklogCeiling;

    /// <summary>Gets or sets the deepest allowed dispatch chain.</summary>
    public int MaxDispatchDepth { get; set; } = DispatchDepthCeiling;

    /// <summary>Gets or sets the most items one read may return.</summary>
    public int MaxReadItems { get; set; } = ReadItemsCeiling;

    /// <summary>Gets or sets the largest read answer in UTF-8 bytes.</summary>
    public int MaxReadResponseBytes { get; set; } = ReadResponseBytesCeiling;

    /// <summary>Refuses a value below 1 or above its built-in ceiling.</summary>
    /// <exception cref="InvalidOperationException">A cap is outside 1 to its ceiling (the text names the setting, never a value of anything else).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Check every cap against 1 and its ceiling.
    /// 2. Throw on the first violation, naming the setting.
    /// </remarks>
    public void Validate()
    {
        Check(nameof(MaxContentBytes), MaxContentBytes, ContentBytesCeiling);
        Check(nameof(MaxItemsPerRun), MaxItemsPerRun, ItemsPerRunCeiling);
        Check(nameof(MaxBacklog), MaxBacklog, BacklogCeiling);
        Check(nameof(MaxDispatchDepth), MaxDispatchDepth, DispatchDepthCeiling);
        Check(nameof(MaxReadItems), MaxReadItems, ReadItemsCeiling);
        Check(nameof(MaxReadResponseBytes), MaxReadResponseBytes, ReadResponseBytesCeiling);
    }

    private static void Check(string name, int value, int ceiling)
    {
        if (value < 1 || value > ceiling)
        {
            throw new InvalidOperationException($"{SectionName}:{name} must be between 1 and {ceiling} (the limits can be lowered, never raised).");
        }
    }
}
