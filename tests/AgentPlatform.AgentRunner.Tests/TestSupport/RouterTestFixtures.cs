// File: RouterTestFixtures.cs
// Shared helpers of the Router step tests (build-router-step, 17.1a): the Classifier / Router agent contract read from the REAL starter template file (so a router test agent has
// exactly the schemas existing router template agents have), a published router agent in a world of the fixed Test Main tenant, and the drawn lines as the node's Lines property.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Text.Json;
using AgentPlatform.AgentContracts;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Fixtures for the Router step tests.</summary>
internal static class RouterTestFixtures
{
    /// <summary>The router agent's instructions (the template's text is long; the scripted model ignores it).</summary>
    public const string Instructions = "You are a classification agent. Choose the single category that fits the item best.";

    /// <summary>The three lines used by most tests: name, description.</summary>
    public static readonly (string Name, string Description)[] ThreeLines =
    {
        ("invoice", "The message sends or asks about an invoice."),
        ("complaint", "The sender is unhappy and wants a person to answer."),
        ("other", "Anything else."),
    };

    /// <summary>Reads the Classifier / Router template's input and output schemas from the real template file in the repository.</summary>
    /// <returns>The input schema text and the output schema text.</returns>
    public static (string Input, string Output) TemplateSchemas()
    {
        var relative = Path.Combine("src", "AgentCatalog", "AgentPlatform.AgentCatalog.Application", "Templates", "Definitions", "classifier-router.template.json");
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, relative)))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            throw new InvalidOperationException("The Classifier / Router template file was not found above the test folder.");
        }

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, relative)));
        return (document.RootElement.GetProperty("inputSchema").GetRawText(), document.RootElement.GetProperty("outputSchema").GetRawText());
    }

    /// <summary>Creates and publishes an agent with the Classifier / Router contract and no tools.</summary>
    /// <param name="world">The world (fixed Test Main tenant, its fixed Maker and Checker).</param>
    /// <returns>The agent id and published version id.</returns>
    public static async Task<(Guid AgentId, Guid VersionId)> CreateRouterAgentAsync(World world)
    {
        var (input, output) = TemplateSchemas();
        return await CreateAgentAsync(world, Instructions, null, 3, 16000, Array.Empty<Guid>(), inputSchemaJson: input, outputSchemaJson: output);
    }

    /// <summary>Builds the node's Lines property for the given lines, each drawn on the edge id returned by <paramref name="edgeOf"/>.</summary>
    /// <param name="lines">Name and description of each line.</param>
    /// <param name="edgeOf">Maps a line name to the id of the edge it is drawn on.</param>
    /// <returns>The JSON text.</returns>
    public static string LinesProperty(IEnumerable<(string Name, string Description)> lines, Func<string, string> edgeOf) =>
        JsonSerializer.Serialize(lines.Select(l => new { edgeId = edgeOf(l.Name), name = l.Name, description = l.Description }));

    /// <summary>A submit_result envelope choosing a category.</summary>
    /// <param name="category">The category.</param>
    /// <param name="reason">The reason.</param>
    /// <param name="status">The envelope status.</param>
    /// <returns>The envelope JSON.</returns>
    public static string Choice(string category, string reason = "It fits.", string status = "succeeded") =>
        JsonSerializer.Serialize(new { status, summary = "Chose a line.", result = new { category, reason } });

    /// <summary>Checks the router constants really come from the contract (so a test fails if the node type key drifts).</summary>
    public static string NodeType => RouterContract.NodeType;
}
