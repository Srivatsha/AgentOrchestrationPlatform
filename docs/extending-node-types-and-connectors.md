# Extending node types and connector operations

This guide is for developers who add to the platform's catalog of what a workflow can do. There are two kinds of extension. A node type is done in code. A connector operation is done in data (a manifest or a migration) unless it needs a new engine, which is code. Neither is editable at run time, and neither can be added from the Console.

- [Add a node type](#add-a-node-type): a new step Workflow Studio can place on a canvas and the Runner can execute.
- [Add a connector operation](#add-a-connector-operation): a new action a tool can name on a connector.

The Console shows the result of both. Workflow Studio's **Node types** reference and Agent Hub's **Node types** tab read the server's descriptor list (`GET /api/v1/node-types`). Agent Hub's **Connectors** tab and the tool editor's operation picker read the operations catalog (`GET /api/v1/connectors` and `GET /api/v1/connectors/{type}/operations`). If you follow this guide, your addition appears there on its own.

## Add a node type

A node type has five parts that must agree: an executor (or an orchestrator branch), its registration, its descriptor, a Studio registry entry, and validation. Tests fail when they disagree, so you find out before a user does.

### 1. Decide where it runs

- **An activity** (the usual case): anything that performs I/O, such as calling a connector, the Harness or a webhook. Write an `INodeExecutor`.
- **The orchestrator**: only for steps that need Durable Task Framework primitives that exist on the orchestration context and never inside an activity (a durable timer, fan-out, a sub-orchestration) or that are a pure computation over run state. These are listed in `src/AgentRunner/AgentPlatform.AgentRunner.Application/Models/ControlNodeTypes.cs` and interpreted inline by `WorkflowOrchestration` (`src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/Orchestration/WorkflowOrchestration.cs` and `WorkflowOrchestration.ControlFlow.cs`). Prefer an activity unless you truly need one of those primitives.

### 2. Write the executor

The contract is `INodeExecutor` in `src/AgentRunner/AgentPlatform.AgentRunner.Application/Interfaces/INodeExecutor.cs`: `bool CanHandle(string nodeType)` and `Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)`. Put the class in `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/NodeExecutors/`, next to `ToolkitActionNodeExecutor.cs`, which is the best model.

Follow the shape the existing executors use:

1. Expose the node type key as `public const string NodeType = "your.type";`. The descriptor test reads this constant by reflection to match your executor to its descriptor, and it fails if the constant is missing or `CanHandle` does not accept it.
2. Read the node's `Properties` bag into a typed options class in `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/Options/` (for example `ToolkitActionNodeOptions.FromProperties`). A missing or invalid property is a `Validation` failure, not an exception.
3. Do the work. This method is the one side-effecting boundary; the orchestrator never crosses it directly.
4. Return a `NodeResult`. Classify every failure (`Transient`, `ToolFailure`, `CredentialFailure`, `Validation` or `Unknown`) so the retry policy can react. An exception must never escape uncategorized.

If the node type has properties that accept `{{ ... }}` bindings, add them to `NodeBindings.Bindable` in `src/AgentRunner/AgentPlatform.AgentRunner.Application/Bindings/NodeBindings.cs`. Only input properties may be bindable. Credential scope names and other pinned configuration must not be.

### 3. Register it

Add one line to the Runner's composition root, `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/DependencyInjection/AgentRunnerInfrastructureServiceCollectionExtensions.cs`, beside the others:

```csharp
services.AddSingleton<INodeExecutor, YourNodeExecutor>();
```

`DefaultNodeExecutorRegistry` resolves an executor by asking each registered `INodeExecutor` whether it `CanHandle` the type, so nothing else changes. An orchestrator-handled type is not registered this way; add its constant to `ControlNodeTypes` and extend `IsOrchestrationHandled`.

### 4. Add the descriptor

The descriptor is the documentation the platform serves. Add one entry to `NodeTypeDescriptorCatalog` in `src/AgentRunner/AgentPlatform.AgentRunner.Application/NodeTypes/NodeTypeDescriptorCatalog.cs` (shapes are in `NodeTypeDescriptor.cs` in the same folder). It states:

- `Key`, `DisplayName`, `Category` (`action`, `decision`, `human` or `control`, the canvas shape), `Group` (the palette group) and `ExecutionModel` (`Activity` or `Orchestration`);
- every property the Runner reads: name exactly as the Runner reads it, type, required, bindable (it must equal `NodeBindings.BindableKeys`), role (`input` or `config`), description, default, allowed values, and `EditableInStudio` (false when the Runner reads it but Studio's editor does not offer it yet);
- the output fields, the retry and failure behaviour, the limits, and one worked example. An example must never contain a secret.

Descriptors are pure data: no I/O, no clock, no randomness.

### 5. Regenerate the Studio fixture

The server list is exported to `frontend/console/src/features/studio/nodeTypes.server.json`, which the Studio parity test reads. After changing the catalog, regenerate it by running the descriptor test with the update switch:

```powershell
$env:NODE_TYPE_FIXTURE_UPDATE = '1'
dotnet test tests/AgentPlatform.AgentRunner.Tests --filter NodeTypeDescriptorTests
Remove-Item Env:NODE_TYPE_FIXTURE_UPDATE
```

Commit the rewritten file. Without the switch, the same test fails when the committed file is stale.

### 6. Add the Studio registry entry

Workflow Studio knows a node type through an `INodeTypeDefinition` (`frontend/console/src/features/studio/domain/nodeTypes/INodeTypeDefinition.ts`). Add a file next to the others in `frontend/console/src/features/studio/domain/nodeTypes/` (for example `harnessTurnNodeType.ts`) and one line in `buildNodeTypeRegistry` in `registry.ts`. The definition gives the `typeId` (the same string as the executor's `NodeType`), the category, the palette group, the property schema and the type's own `validate` rule. Action types that support retry spread `RETRY_POLICY_SCHEMA` from `retryPolicy.ts`. The Toolkit Action type (`toolkitHttpNodeType.ts`) is catalog-driven: its editor (`ConnectorOperationPicker.tsx`) offers connector, then operation, then that operation's fields from the input schema in the operations catalog, and a Planned connector or operation is shown disabled and refused by `validate()` with `CONNECTOR_NOT_AVAILABLE` or `OPERATION_NOT_AVAILABLE`. A new Available operation therefore appears in Studio with no Studio code change; its simple input properties become node properties of the same name. Url, Method and Body belong to HttpApi `request` only (Url stays `required` in the descriptor, and Studio asks for it only for that operation).

The canvas, palette, property editor and validator all work from the registry, so nothing else needs to know about the new type by name.

### 7. Validation and the promotion gate

- **Studio** checks a node while the author works: `GraphValidator.ts` (`frontend/console/src/features/studio/domain/validation/`) calls your definition's `validate`.
- **The server** refuses a graph at promotion. `PromotionGraphValidator` (`src/WorkflowRegistry/AgentPlatform.WorkflowRegistry.Application/Validation/PromotionGraphValidator.cs`) holds a table of every node type that can run with the properties it cannot run without. An unknown type is refused, never waved through. Add your type and its required properties there. It deliberately mirrors the Studio rules, so change both.

### 8. Replay-safe and deterministic rules

Workflow runs are Durable Task Framework orchestrations, replayed from history. Break these rules and in-flight runs corrupt:

- Orchestration code must be deterministic: no `DateTime.UtcNow`, `Guid.NewGuid()`, random numbers, threads, or reads of configuration or the environment. Use the orchestration context's own time and ids.
- All I/O happens in activities (your `INodeExecutor`), never in the orchestration.
- A change to the orchestration's decisions, including a constant such as `MaxGraphIterations`, changes what a replay computes. Ship it under a new orchestration version (`WorkflowOrchestration.OrchestrationVersion`, and the matching name and version the Gateway schedules with) so in-flight runs finish on the old one. An activity-only node type, which is the usual case, does not change the orchestrator at all.
- The descriptor catalog is static data and stays that way.

### 9. Tests to add

- **Descriptor parity:** `tests/AgentPlatform.AgentRunner.Tests/Unit/NodeTypeDescriptorTests.cs` already fails when a registered executor or control type has no descriptor, when a descriptor has nothing behind it, when a `Bindable` flag disagrees with `NodeBindings`, when an executor's options read a key the descriptor does not list, and when the committed fixture is stale. A new type usually needs no new test there, only a complete descriptor.
- **Studio parity:** `frontend/console/src/features/studio/domain/nodeTypes/nodeTypeParity.test.ts` compares the registry with the fixture (keys and order, display name, category, palette group, and every property flagged `EditableInStudio`: type, required, role, bindable, default and allowed values). The server descriptors are the source of truth and the test has no allow-list: any disagreement fails it, so Studio is changed to match.
- **The executor:** unit tests in `tests/AgentPlatform.AgentRunner.Tests/Unit/` (see `ToolkitActionNodeExecutorTests.cs`) and, where it calls something real, an integration test (see `ToolkitActionNodeExecutorRealIntegrationTests.cs`).
- **Replay:** if you touched the orchestrator, add or extend a test under `tests/AgentPlatform.AgentRunner.Tests/ReplayTests/` that replays a recorded history (`GoldenHistories`) against the new code.
- **Studio:** a vitest for the definition's `validate` (see `flowControlNodeTypes.test.ts`).

## Add a connector operation

The connector catalog is **data**: a connector is a row in `connectors.ConnectorRegistry` and each action a tool can name on it is a row in `connectors.ConnectorOperations` (key, schemas, side effect, risk, status, schema version). An **engine** is the code that runs those operations. Adding an operation or a connector on an engine the platform already has is data work; adding a new kind of engine is code work. No API writes the catalog, and the Console has no screen to edit it.

Direction: [ADR 0001, connector framework](architecture/decisions/0001-connector-framework.md) (engines in code, connector definitions as data) is the design this follows. It describes more than exists: today the only runtime engine is `HttpApi`, and the connector builder, relational, document and MCP engines it describes are future chunks, not built.

Every connector row has an **EngineType** (the code family that runs it: `HttpApi`, `Browser`, `Slack`) and a **Source**, which says where the row came from. The Console shows both, read-only.

| Source | Meaning |
| --- | --- |
| `Builtin` | Registered by a runtime at Runner start, from an embedded manifest. |
| `Migration` | Seeded by a schema migration: the Planned connectors, which have no runtime. |
| `Definition` | Reserved for a later connector builder. Nothing writes it yet. |

### The honesty rule

An operation's `Status` is `Available` **only** when the platform has a runtime for it **and** a test executes it. `Planned` means described only: the Console shows it so people can see what is coming, and the platform refuses it everywhere. Never mark an operation Available to make a screen look fuller.

### Where each kind of change goes

| You want to | What to add |
| --- | --- |
| A new operation, or a new connector, on an engine that already exists (for example another HTTP operation) | A manifest: `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/Manifests/<Name>.connector.json`. |
| Describe a connector or operations that have no runtime yet (Planned) | A schema migration in `src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/Schema/`, modelled on `0044_Connectors_OperationsCatalog.sql`. |
| A new kind of engine | Code: an `IToolConnector`, its registration in the Toolkit's dependency injection, an `EngineType` value, and a manifest. |

### 1. Add a manifest (Available operations)

A manifest is an embedded resource named `*.connector.json` in `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/Manifests/`. `HttpApi.connector.json` there is the model. It carries `manifestVersion`, `connectorType`, `displayName`, `version`, `engineType`, `platformFeatures`, and a list of `operations`. Each operation has:

- `key` (lower case letters, digits and underscores only), `displayName`, `category` (the Console groups by it) and `description`;
- `inputSchema` and `outputSchema`, JSON Schema objects. HttpApi's input schema holds the pinned settings (method, URL, argument mapping) under `x-operationConfigSchema`; the Console strips that member when it prefills a tool's input schema;
- `sideEffect` (`Read` or `Write`), `risk` (`Normal` or `High`; flag clearly anything that can run script, change browser storage or block the user), `credentialScopeHint` (a scope name, never a secret and never a binding), `status`, `minConnectorVersion` and `sortOrder`.

The parser is `ConnectorManifestParser` (`src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/Manifests/ConnectorManifestParser.cs`); it rejects an invalid manifest, and `EmbeddedConnectorDefinitionSource` loads every embedded manifest once. A manifest only marks an operation Available for an engine the process can construct.

The Agent Runner registers the manifests at start. `ConnectorCatalogRegistrationHostedService` (`src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/Orchestration/ConnectorCatalogRegistrationHostedService.cs`) feeds each definition to `IConnectorRegistrationService.RegisterAsync`, which upserts the connector row and its operations (Source `Builtin`) and raises an operation's `SchemaVersion` when its schemas change. A transient database failure is retried with backoff and never stops the Runner; an invalid manifest, or a connector type with no runtime in the process, is logged and refused. This is why HttpApi's `request` operation is not in any migration: it appears when a Runner starts.

If an operation takes secret text, the input schema offers a credential scope reference (see `type_into` and `secureTextRef` in migration 0044), never a free-text secret. The Console shows such a reference as a scope name and offers no field to type a secret into.

### 2. Describe a Planned connector with a migration

Planned connectors (BrowserAutomation and Slack today) come from `0044_Connectors_OperationsCatalog.sql`, with Source `Migration` and Status `Planned`. To describe more, add a migration with the next free number (take it when you finish, not when you start). Insert with a `MERGE` on the natural key (`ConnectorType`, `OperationKey`) so it is safe to run again; for a new connector, add its `connectors.ConnectorRegistry` row (with its `EngineType`) first. The application role is denied INSERT, UPDATE and DELETE on these tables, so only migrations and the Runner's registrar write them.

### 3. Add a new engine (code)

An engine implements `IToolConnector` (`src/AgentToolkit/AgentPlatform.AgentToolkit.Application/Interfaces/IToolConnector.cs`): `ConnectorType`, `ConnectAsync` (attach to the session the Runtime already opened; never open your own connection or fetch credentials), `InvokeAsync` (perform one call, return a trimmed result, classify failures) and `DisconnectAsync`. The model is `HttpApiConnector` in `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/ExternalServices/HttpApiConnector.cs`; it has a simulated twin, `SimulatedHttpApiConnector`, for test runs.

Register it in `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/DependencyInjection/AgentToolkitServiceCollectionExtensions.cs`: add its factory to the dictionary given to `InMemoryConnectorRegistry` (and the simulated one to `InMemorySimulatedConnectorRegistry`), keyed by its type key. Then add its manifest, with its `engineType`.

### 4. For HttpApi: the allow-list and credential scope

An HttpApi operation sends requests to the outside world, so two guards apply and your operation must not weaken either:

- **Outbound allow-list:** `IOutboundUrlAllowlistPolicy` (`OutboundUrlAllowlistPolicy` in `src/AgentToolkit/AgentPlatform.AgentToolkit.Infrastructure/Security/`) checks the final URL, and a connect-time handler re-checks the resolved address so a private address is refused.
- **Credential scope:** the secret is never in the tool or the workflow. A tool names a credential target type and a scope name; the Credential Broker checks the secret out for the call, and the connector rides the session's `Authorization`. Do not log request URLs, because a bound URL can hold a secret.

`HttpApiToolMapper` (`src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/HttpApiToolMapper.cs`) maps a pinned tool's configuration and the model's arguments to the request. The model never sets the method, URL or headers.

### 5. The two refusal codes

The platform, not the database, enforces availability. Both codes are in `ConnectorOperationRule` (`src/AgentCatalog/AgentPlatform.AgentCatalog.Domain/Rules/ConnectorOperationRule.cs`) and arrive as the problem member `code`:

- `CONNECTOR_NOT_AVAILABLE`: the connector has no Available operation at all (Browser, Slack today).
- `OPERATION_NOT_AVAILABLE`: the connector is partly available but the named operation is Planned.

A tool version that names such a connector or operation is refused at four points: saving a draft (400), publishing, promotion, and run time (`PinnedToolBinding`, `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/AgentInvoke/PinnedToolBinding.cs`, refuses before anything executes). A tool version with an empty operation key uses the connector's default operation, which is `request` for HttpApi and none for any other connector. The Console words both codes plainly (`publishErrors.ts`) and shows Planned operations disabled in the tool editor.

### 6. Tests to add

- Real-database catalog tests: `tests/AgentPlatform.AgentCatalog.Tests/Integration/ConnectorOperationsCatalogTests.cs` (for example `MigrationSeed_HasNoAvailableOperation`: nothing a migration seeds is Available), `tests/AgentPlatform.AgentToolkit.Tests/Persistence/ConnectorOperationCatalogStoreTests.cs` and `ConnectorRegistrationRealDatabaseTests.cs`.
- Manifest parsing: `tests/AgentPlatform.AgentToolkit.Tests/Manifests/ConnectorManifestParserTests.cs`; Runner start registration: `tests/AgentPlatform.AgentRunner.Tests/Integration/ConnectorCatalogRegistrationHostedServiceTests.cs`.
- Refusal at draft save, publish, promotion and run: `tests/AgentPlatform.AgentCatalog.Tests/Integration/ToolConnectorOperationTests.cs`.
- The API: `tests/AgentPlatform.WebApiGateway.Tests/Integration/ConnectorOperationsHttpTests.cs`.
- The test that executes the operation, before you mark it Available (for HttpApi, `tests/AgentPlatform.AgentToolkit.Tests/Contract/HttpApiConnectorContractTests.cs`).
- The Console: nothing to add for a new row; the catalog screens render whatever the API returns. Run the Console suite and `npm run build` before you finish.

Remember the repository rules: a header comment on every file, a doc comment on every method with a "Steps:" walkthrough where it has logic, NLog only, and no write to `docs/platform-status.md` or the implementation log from a build chunk branch.

