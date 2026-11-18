// File: SecretHealth.cs
// The secret-health status (VS-08, VS-15): per secret NAME a state (Ok, RotationNeeded, RefusedRefresh) and a fixed reason string. Names and fixed
// enum strings only: never a value, a key id, a path or a version label. The provider implements it; the Platform API exposes it to Admins.

namespace AgentPlatform.Secrets.Application;

/// <summary>The state of one secret.</summary>
public enum SecretHealthState
{
    /// <summary>Nothing to do.</summary>
    Ok = 0,

    /// <summary>A key is older than Secrets:Rotation:MaxAgeDays, or only one key remains where two are expected.</summary>
    RotationNeeded,

    /// <summary>The last refresh brought a key set the host refused; the last good one is in use.</summary>
    RefusedRefresh,
}

/// <summary>The fixed reason strings reported with a state.</summary>
public static class SecretHealthReasons
{
    /// <summary>No reason (state Ok).</summary>
    public const string None = "None";

    /// <summary>A key passed the maximum age.</summary>
    public const string KeyTooOld = "KeyTooOld";

    /// <summary>Only one key remains where primary and secondary are expected.</summary>
    public const string SingleKeyOnly = "SingleKeyOnly";

    /// <summary>Maps a refusal to its reason string.</summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The enum name as text.</returns>
    public static string For(KeySetRefusal refusal) => refusal.ToString();
}

/// <summary>One secret's status (name and fixed strings only).</summary>
/// <param name="Name">The logical secret name.</param>
/// <param name="State">The state.</param>
/// <param name="Reason">A fixed reason string from <see cref="SecretHealthReasons"/> or a <see cref="KeySetRefusal"/> name.</param>
public sealed record SecretHealthItem(string Name, SecretHealthState State, string Reason);

/// <summary>Reports the health of the secrets this host holds.</summary>
public interface ISecretHealth
{
    /// <summary>Gets the status of every secret the host has read, ordered by name.</summary>
    /// <returns>Names, states and fixed reasons only.</returns>
    IReadOnlyList<SecretHealthItem> GetHealth();
}

/// <summary>The health report of a host whose secrets seam is inactive (Development with no provider): nothing is held, so nothing is reported.</summary>
public sealed class EmptySecretHealth : ISecretHealth
{
    /// <inheritdoc/>
    public IReadOnlyList<SecretHealthItem> GetHealth() => Array.Empty<SecretHealthItem>();
}
