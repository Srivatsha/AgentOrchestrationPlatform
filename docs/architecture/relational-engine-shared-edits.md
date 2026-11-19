# Relational engine: shared-file edits (`build-data-engine-relational`)

<!-- File: relational-engine-shared-edits.md. The ledger of every edit this chunk made OUTSIDE its own projects (src/RelationalEngine/*, tests/AgentPlatform.RelationalEngine.Tests),
     with file, line and exact text, as required by docs/architecture/relational-engine-scope.md and the threat model's sign-off conditions (section 12). Line numbers are
     those on branch feat/data-relational at the Backend Dev's last commit; later edits by other chunks move them. Every edit is additive; none restructures code. -->

- **Recorded:** 2026-11-19 by Backend Dev (relational).
- **Never touched:** Credential Broker, credentials, secrets, tokens, Audit code, `ConnectorManifestValidator`, `ConnectorManifestModels`, `ToolkitInvokerAdapter`, the node executors.

## Production code

| # | File | Line | Edit (exact text) |
|---|---|---|---|
| 1 | `src/AgentCatalog/AgentPlatform.AgentCatalog.Domain/Rules/ConnectorOperationRule.cs` | 73-74 | `HasRuntime` body gained one clause: `        IsLegacyRequest(...) \|\| IsDefinition(...) \|\| IsReadDocument(connectorType, effectiveOperationKey)` (unchanged) then the new line `        \|\| IsRelational(connectorType, effectiveOperationKey);` |
| 2 | same | 76-81 | New helper after `HasRuntime`: `public static bool IsRelational(string? connectorType, string? effectiveOperationKey) => string.Equals(connectorType, "Relational", StringComparison.Ordinal) && effectiveOperationKey is "query" or "read_table" or "describe_schema";` (with its doc comment) |
| 3 | `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/PinnedToolBinding.cs` | 134 | `if (definition.IsDefinitionBacked \|\| ConnectorOperationRule.IsDefinition(definition.ConnectorType, definition.EffectiveOperationKey) \|\| ConnectorOperationRule.IsRelational(definition.ConnectorType, definition.EffectiveOperationKey))` (added the last operand) |
| 4 | same | 142 | `if (definition.Pin is null \|\| !(ConnectorOperationRule.IsDefinition(definition.ConnectorType, definition.EffectiveOperationKey) \|\| ConnectorOperationRule.IsRelational(definition.ConnectorType, definition.EffectiveOperationKey)))` (the `!IsDefinition(...)` operand is now `!(IsDefinition \|\| IsRelational)`) |
| 5 | `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/DefinitionToolRuntime.cs` | 61 | `public sealed partial class DefinitionToolRuntime` (added `partial`; the relational dispatch lives in the new file below) |
| 6 | same | 93 | `private readonly AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? _relational;` |
| 7 | same | 105, 108-111 | ctor gained the optional last parameter `AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? relational = null` (with its `param` doc) and the statement `_relational = relational;` (an optional parameter, so every existing `new DefinitionToolRuntime(...)` call and the DI registration `AddSingleton<DefinitionToolRuntime>()` are unchanged) |
| 8 | same | 140 | `if (IsRelationalTool(call)) { return await RunRelationalAsync(call, cancellationToken).ConfigureAwait(false); } // build-data-engine-relational` (first statement after `var tool = call.Tool;`) |
| 9 | same | 152 | `if (string.Equals(version.Engine, "Relational", StringComparison.Ordinal)) { return await RunRelationalAsync(call, cancellationToken).ConfigureAwait(false); } // build-data-engine-relational` (right after the version is loaded and found Published or Deprecated) |
| 10 | `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/DefinitionToolRuntime.Relational.cs` | new file | `IsRelationalTool` and `RunRelationalAsync`: build a `RelationalToolCall` from the run context and the pinned tool version and map the outcome onto `DefinitionToolOutcome` |
| 11 | `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/DependencyInjection/AgentRunnerInfrastructureServiceCollectionExtensions.cs` | 141 | the ONE registration line, after `services.AddDocumentReading(configuration);`: `AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection.RelationalEngineServiceCollectionExtensions.AddRelationalEngine(services, configuration); // build-data-engine-relational: ...` (the Worker's `Program.cs` is unchanged: it reaches the engine through this composition, like the PDF adapter) |
| 12 | `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentPlatform.AgentRunner.Infrastructure.csproj` | 20-21 | a comment and `<ProjectReference Include="..\..\RelationalEngine\AgentPlatform.RelationalEngine.Infrastructure\AgentPlatform.RelationalEngine.Infrastructure.csproj" />` |
| 13 | `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/Manifests/Relational.connector.json` | new file | the catalog manifest of connector `Relational` (engine `Relational`): operations `query`, `read_table`, `describe_schema`, all `Read`, `Available`, not internal. Embedded by the existing `Manifests\*.connector.json` glob; the catalog writes the rows Available only for a Runner whose registry reports `Relational` (`RelationalAwareConnectorRegistry`, composed by `AddRelationalEngine`) |
| 14 | `AgentOrchestrationPlatform.sln` | 260-270 and the matching `NestedProjects` / configuration entries | `dotnet sln add` of the four engine projects (solution folder `src/RelationalEngine`) and the test project (38 added lines in total, nothing else rewritten) |

## Existing tests changed (counts of shipped connectors, the same kind of edit the Documents chunk made)

| File | Line | Edit |
|---|---|---|
| `tests/AgentPlatform.AgentToolkit.Tests/Manifests/ConnectorManifestParserTests.cs` | 70 | the expected shipped connector types are now `Documents`, `HttpApi`, `Relational` |
| `tests/AgentPlatform.AgentRunner.Tests/Integration/ConnectorCatalogRegistrationHostedServiceTests.cs` | 124-132, 149-155, 169-175 | three tests that count one Error per shipped or reported connector now expect three (HttpApi, Documents, Relational) and assert Relational by name |

## What the engine did NOT change on purpose

- `ConnectorManifestValidator` and the HTTP manifest models are untouched. A Relational definition is parsed by `RelationalManifestParser` (in `AgentPlatform.RelationalEngine.Application`). The Platform API's save, import and publish paths for definitions still validate with the HTTP validator and therefore cannot accept a Relational manifest yet: wiring the parser into those paths (a branch on `engine`) is a follow-up for the chunk that exposes Relational definitions in the Console, and it needs no connection.
- No Platform API route, no migration (the Data Dev owns `Connectors_RelationalConnectionDetails` and the introspection-proposal place, E5), no status docs.
