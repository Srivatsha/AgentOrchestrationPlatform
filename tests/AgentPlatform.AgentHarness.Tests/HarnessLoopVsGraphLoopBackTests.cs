// File: a dedicated, explicit test file for component-technical-specification.md §8's own
// requirement that this component's internal tool-call loop be "clearly distinguished in code
// and tests" from the workflow graph's own loop-back edges (a different mechanism entirely,
// established in Tier 0's walking skeleton — see build-walking-skeleton's GraphWalkerService/
// WorkflowOrchestration). AgentHarnessServiceTests already proves the behavioral property
// (iterations reset per call); this file asserts the structural property: nothing in this
// component's own request/result contracts even has a vocabulary for graph position or
// loop-back edges, by reflecting over their public members.

using System.Reflection;
using AgentPlatform.AgentHarness.Application.Dtos;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>
/// Structural proof that <see cref="HarnessRequest"/>/<see cref="HarnessResult"/> carry no
/// graph-loop-back vocabulary — this component's loop is exclusively about one node's own
/// reasoning, never about which graph node runs next.
/// </summary>
public class HarnessLoopVsGraphLoopBackTests
{
    private static readonly string[] ForbiddenNameFragments = { "Graph", "Edge", "NextNode", "LoopBack" };

    /// <summary>
    /// Reflects over every public property of <see cref="HarnessRequest"/> and
    /// <see cref="HarnessResult"/> and asserts none of them names a graph-loop-back concept —
    /// if a future change ever added, say, a "NextNodeId" or "LoopBackEdge" property to either
    /// type (conflating this component's own per-node loop with the graph interpreter's separate
    /// loop-back mechanism), this test fails immediately, by name, rather than relying on a
    /// reviewer noticing during a later, unrelated change.
    /// </summary>
    [Fact]
    public void HarnessContracts_ExposeNoGraphLoopBackVocabulary()
    {
        var typesToCheck = new[] { typeof(HarnessRequest), typeof(HarnessResult) };

        foreach (var type in typesToCheck)
        {
            var propertyNames = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);

            foreach (var propertyName in propertyNames)
            {
                foreach (var forbidden in ForbiddenNameFragments)
                {
                    Assert.False(
                        propertyName.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                        $"{type.Name}.{propertyName} appears to encode a graph-loop-back concept ('{forbidden}'), " +
                        "which conflates this component's own internal tool-call loop with the workflow graph's separate loop-back mechanism.");
                }
            }
        }
    }

    /// <summary>
    /// <see cref="HarnessOutcome.MaxIterationsExceeded"/>'s own XML doc comment states the
    /// distinction explicitly — this test simply confirms the enum member exists with that exact
    /// name, so the documented guarantee has a compiled anchor a future rename would break loudly.
    /// </summary>
    [Fact]
    public void HarnessOutcome_DefinesMaxIterationsExceeded_AsItsOwnDistinctCeiling()
    {
        Assert.True(Enum.IsDefined(typeof(HarnessOutcome), HarnessOutcome.MaxIterationsExceeded));
    }
}
