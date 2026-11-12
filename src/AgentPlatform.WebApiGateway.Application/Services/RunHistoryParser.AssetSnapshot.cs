// File: RunHistoryParser.AssetSnapshot.cs
// The asset-snapshot part of RunHistoryParser (partial class, like the step-details part). The Agent
// Runner records the assets a run binds as the result of one ResolveAssetsActivity. This reads that
// recorded result back so the Gateway knows which values the run saw and which were secret.
//
// Tolerant of old histories: no such activity, or one that never completed, is "None". But a completed
// result that cannot be understood is "Unreadable", never "None": the caller treats it as a reason to
// withhold, because it cannot tell whether a secret is in there. The engine's serializer adds "$type"
// markers (also inside the dictionary); those are noise and skipped. A missing IsSecret field (a result
// recorded before the flag existed) reads as false.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Models;

namespace AgentPlatform.WebApiGateway.Application.Services;

public static partial class RunHistoryParser
{
    /// <summary>The suffix of the asset lookup activity's recorded name.</summary>
    private const string ResolveAssetsActivityNameSuffix = "ResolveAssetsActivity";

    /// <summary>DurableTask.Core.History.EventType values for the orchestration start and a started child.</summary>
    private const int EventExecutionStarted = 0;
    private const int EventSubOrchestrationInstanceCreated = 7;

    /// <summary>
    /// Reads the asset lookup a run recorded.
    /// </summary>
    /// <param name="historyJson">The raw history JSON array, or null.</param>
    /// <returns>The snapshot: None when absent, Read with entries, or Unreadable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank history is None. History that is not a JSON array is None too: the step parser treats it as
    ///    "no steps", so there is nothing to show that could carry a secret.
    /// 2. Find the TaskScheduled events of the lookup activity, remember their ids, then take the
    ///    TaskCompleted event with a matching TaskScheduledId (a failed lookup is None: no values were handed out).
    /// 3. Parse the result as {"Assets":{name:{Kind,ValueJson,IsSecret}}}. Any shape surprise is Unreadable.
    /// </remarks>
    public static RunAssetSnapshot ExtractAssetSnapshot(string? historyJson)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return RunAssetSnapshot.None;
        }

        try
        {
            using var document = JsonDocument.Parse(historyJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return RunAssetSnapshot.None;
            }

            var lookupTaskIds = new HashSet<int>();
            foreach (var e in document.RootElement.EnumerateArray())
            {
                switch (GetInt(e, "EventType"))
                {
                    case EventTaskScheduled:
                        if (GetString(e, "Name") is { } name
                            && name.EndsWith(ResolveAssetsActivityNameSuffix, StringComparison.Ordinal)
                            && GetInt(e, "EventId") is { } scheduledId)
                        {
                            lookupTaskIds.Add(scheduledId);
                        }

                        break;
                    case EventTaskCompleted:
                        if (GetInt(e, "TaskScheduledId") is { } completedId && lookupTaskIds.Contains(completedId))
                        {
                            return ReadSnapshot(GetString(e, "Result"));
                        }

                        break;
                }
            }

            return RunAssetSnapshot.None;
        }
        catch (JsonException)
        {
            return RunAssetSnapshot.None;
        }
    }

    /// <summary>
    /// Reads the sub-workflow runs a history started. A child workflow resolves its own assets in its own history, so
    /// the masker must read those too.
    /// </summary>
    /// <param name="historyJson">The raw history JSON array, or null.</param>
    /// <returns>The parent's instance id (from its ExecutionStarted event) and the child instance ids (from its SubOrchestrationInstanceCreated events).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank or non-array history has no children (the asset parser treats it the same way).
    /// 2. ExecutionStarted gives the parent's instance id; each SubOrchestrationInstanceCreated gives a child InstanceId.
    ///    A created event with no readable InstanceId is Unreadable.
    /// </remarks>
    public static RunChildInstances ExtractChildInstances(string? historyJson)
    {
        if (string.IsNullOrWhiteSpace(historyJson))
        {
            return RunChildInstances.None;
        }

        try
        {
            using var document = JsonDocument.Parse(historyJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return RunChildInstances.None;
            }

            string? parentId = null;
            var children = new List<string>();
            foreach (var e in document.RootElement.EnumerateArray())
            {
                switch (GetInt(e, "EventType"))
                {
                    case EventExecutionStarted:
                        if (e.TryGetProperty("OrchestrationInstance", out var instance))
                        {
                            parentId ??= GetString(instance, "InstanceId");
                        }

                        break;
                    case EventSubOrchestrationInstanceCreated:
                        if (GetString(e, "InstanceId") is { Length: > 0 } childId)
                        {
                            children.Add(childId);
                        }
                        else
                        {
                            return new RunChildInstances(parentId, children, Unreadable: true);
                        }

                        break;
                }
            }

            return new RunChildInstances(parentId, children, Unreadable: false);
        }
        catch (JsonException)
        {
            return RunChildInstances.None;
        }
    }

    /// <summary>Parses the recorded lookup result; anything unexpected is Unreadable.</summary>
    /// <param name="resultJson">The TaskCompleted result text.</param>
    private static RunAssetSnapshot ReadSnapshot(string? resultJson)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return RunAssetSnapshot.Unreadable;
            }

            using var result = JsonDocument.Parse(resultJson);
            if (result.RootElement.ValueKind != JsonValueKind.Object
                || !result.RootElement.TryGetProperty("Assets", out var assets)
                || assets.ValueKind != JsonValueKind.Object)
            {
                return RunAssetSnapshot.Unreadable;
            }

            var entries = new List<AssetSnapshotEntry>();
            foreach (var asset in assets.EnumerateObject())
            {
                if (asset.Name == TypeMarkerProperty)
                {
                    continue;
                }

                if (asset.Value.ValueKind != JsonValueKind.Object)
                {
                    return RunAssetSnapshot.Unreadable;
                }

                var isSecret = false;
                if (asset.Value.TryGetProperty("IsSecret", out var flag))
                {
                    if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                    {
                        return RunAssetSnapshot.Unreadable;
                    }

                    isSecret = flag.ValueKind == JsonValueKind.True;
                }

                string? valueJson = null;
                if (asset.Value.TryGetProperty("ValueJson", out var value))
                {
                    if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    {
                        return RunAssetSnapshot.Unreadable;
                    }

                    valueJson = value.GetString();
                }

                entries.Add(new AssetSnapshotEntry(asset.Name, valueJson, isSecret));
            }

            return new RunAssetSnapshot(AssetSnapshotStatus.Read, entries);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return RunAssetSnapshot.Unreadable;
        }
    }
}
