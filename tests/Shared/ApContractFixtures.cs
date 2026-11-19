// File: ApContractFixtures.cs
// Reads the accounts-payable (AP) contract fixtures committed under tests/Shared/ApContract: the Document Extractor input and output schemas, the
// Validator input and output schemas, a valid and an invalid extractor result, a purchase order reference and a transform mapping. Every test project
// that needs them links this file and the JSON files (see its csproj; the files are copied to Fixtures/ap beside the test assembly). They are shaped like the
// real AP exception case and are test data only: the starter agents themselves are a later chunk.

using System.Text.Json;

/// <summary>Loads the AP contract fixtures.</summary>
internal static class ApContractFixtures
{
    /// <summary>Reads a fixture file as text.</summary>
    /// <param name="fileName">The file name, for example <c>doc-extractor-output.schema.json</c>.</param>
    /// <returns>The file text.</returns>
    public static string Read(string fileName) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ap", fileName));

    /// <summary>Reads a fixture and re-serializes it compactly (so it is one line, as stored in the database).</summary>
    /// <param name="fileName">The file name.</param>
    /// <returns>Compact JSON.</returns>
    public static string Compact(string fileName)
    {
        using var document = JsonDocument.Parse(Read(fileName));
        return JsonSerializer.Serialize(document.RootElement);
    }

    /// <summary>The Document Extractor input schema.</summary>
    public static string ExtractorInput => Compact("doc-extractor-input.schema.json");

    /// <summary>The Document Extractor output schema (the envelope's result).</summary>
    public static string ExtractorOutput => Compact("doc-extractor-output.schema.json");

    /// <summary>The Validator input schema.</summary>
    public static string ValidatorInput => Compact("validator-input.schema.json");

    /// <summary>The Validator output schema.</summary>
    public static string ValidatorOutput => Compact("validator-output.schema.json");

    /// <summary>A result that conforms to <see cref="ExtractorOutput"/>.</summary>
    public static string ExtractorResultValid => Compact("extractor-result.valid.json");

    /// <summary>A result that breaks <see cref="ExtractorOutput"/> in several ways.</summary>
    public static string ExtractorResultInvalid => Compact("extractor-result.invalid.json");

    /// <summary>The transform mapping from the extractor's result to the validator's input (the extractor node id is <c>extract</c>).</summary>
    public static string TransformMapping => Compact("transform-ap-subject.mapping.json");

    /// <summary>The schema the transform node declares for its own output.</summary>
    public static string TransformOutputSchema => Compact("transform-ap-subject.output.schema.json");

    /// <summary>Wraps a result in a submit_result envelope.</summary>
    /// <param name="resultJson">The result JSON.</param>
    /// <param name="status">The envelope status.</param>
    /// <returns>The envelope JSON.</returns>
    public static string Envelope(string resultJson, string status = "succeeded") =>
        "{\"status\":\"" + status + "\",\"result\":" + resultJson + ",\"summary\":\"Extracted the invoice.\",\"confidence\":0.9}";
}
