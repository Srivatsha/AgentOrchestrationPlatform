// File: RunOriginLabelTests.cs
// Pins the label rules of build-run-origin (RunOrigin.Build) without a database: a person, a re-run, each trigger type, a missing name,
// and the kind parser behind the startedByKind filter.

using AgentPlatform.WebApiGateway.Application.Dtos;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Label and kind rules of run origin.</summary>
public sealed class RunOriginLabelTests
{
    private const string Dot = " · ";

    /// <summary>A person shows the display name only; a re-run adds " · Run again" and sets the flag.</summary>
    [Fact]
    public void Person_AndRerun()
    {
        Assert.Equal(new RunStartedBy("Person", "Priya Shah", false), RunOrigin.Build("Person", "Priya Shah", null, null, "wf", false));
        Assert.Equal(new RunStartedBy("Person", "Priya Shah" + Dot + "Run again", true), RunOrigin.Build("Person", "Priya Shah", null, null, "wf", true));
    }

    /// <summary>A person whose user row is gone shows "Unknown", never an empty label.</summary>
    [Fact]
    public void Person_WithNoDisplayName_IsUnknown() =>
        Assert.Equal("Unknown", RunOrigin.Build("Person", null, null, null, null, false).Label);

    /// <summary>Queue and Email use the queue and intake names; Schedule and Webhook use the workflow name; a missing name leaves the type alone.</summary>
    [Fact]
    public void Triggers_UseTypeAndName()
    {
        Assert.Equal("Queue" + Dot + "Swyft Demo invoices", RunOrigin.Build("Queue", null, "Swyft Demo invoices", null, "wf", false).Label);
        Assert.Equal("Email" + Dot + "Swyft invoices inbox", RunOrigin.Build("Email", null, null, "Swyft invoices inbox", "wf", false).Label);
        Assert.Equal("Schedule" + Dot + "Monday report", RunOrigin.Build("Schedule", null, null, null, "Monday report", false).Label);
        Assert.Equal("Webhook" + Dot + "Hook flow", RunOrigin.Build("Webhook", null, null, null, "Hook flow", false).Label);
        Assert.Equal("Queue", RunOrigin.Build("Queue", null, null, null, "wf", false).Label);
    }

    /// <summary>The filter parser accepts the five kinds in any case and refuses anything else.</summary>
    [Theory]
    [InlineData("person", "Person", true)]
    [InlineData(" QUEUE ", "Queue", true)]
    [InlineData("Email", "Email", true)]
    [InlineData("schedule", "Schedule", true)]
    [InlineData("WEBHOOK", "Webhook", true)]
    [InlineData("People", "", false)]
    [InlineData("", "", false)]
    [InlineData(null, "", false)]
    public void TryParseKind_AcceptsOnlyTheFiveKinds(string? input, string expected, bool valid)
    {
        Assert.Equal(valid, RunOrigin.TryParseKind(input, out var kind));
        Assert.Equal(expected, kind);
    }
}
