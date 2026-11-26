// File: ScratchDatabaseFactAttribute.cs
// Owner rule (2026-11-20): only AgentPlatformDev and AgentPlatformOwnerTest exist; no test run may create, recreate or drop a database.
// A test that needs a scratch database of its own (a migration replay over an empty schema, a lab database) uses this attribute instead of [Fact]:
// it is SKIPPED unless AGENTPLATFORM_ALLOW_SCRATCH_DATABASES=1 is set explicitly by the owner for that run. Linked into each test project that needs it.

using Xunit;

namespace AgentPlatform.Tests.Shared;

/// <summary>A fact that runs only when the owner explicitly allows scratch databases for the run.</summary>
public sealed class ScratchDatabaseFactAttribute : FactAttribute
{
    /// <summary>The environment variable that must equal "1" for the test to run.</summary>
    public const string Variable = "AGENTPLATFORM_ALLOW_SCRATCH_DATABASES";

    /// <summary>Creates the attribute and sets Skip unless the opt-in variable is "1".</summary>
    public ScratchDatabaseFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            Skip = $"Creates a scratch database; skipped by default (only Dev and OwnerTest may exist). Set {Variable}=1 to run it.";
        }
    }
}
