# Extending node types and connectors

This page is for developers. Everything Workflow Studio can place on a canvas, and everything a tool can ask a connector to do, is defined by the platform. Neither can be added or changed from the Console. This page says where each one comes from. The full steps are in `docs/extending-node-types-and-connectors.md` in the repository.

## Where node types come from

A node type is code plus a descriptor. A developer writes the step's executor in the Agent Runner, registers it, adds a descriptor that lists its properties, outputs, behaviour, limits and an example, and adds a Studio registry entry. The platform serves the descriptors from `GET /api/v1/node-types`, and both Workflow Studio's **Node types** reference and the [Agent Hub](/help/agent-hub#node-types) tab read that list, so a new type appears in them by itself. Tests fail if the executors, the descriptors and Studio disagree.

## Where connector operations come from

The connector catalog is data. Each connector has an engine (the code that runs it) and each operation has a schema, a side effect, a risk and a status.

- **Available**: the platform has a runtime for the operation and a test that runs it. A runtime registers its connectors from a manifest when the Agent Runner starts.
- **Planned**: described only. These come from a schema migration. They show in the [Agent Hub](/help/agent-hub#connectors-and-operations) so you can see what is coming, and the platform refuses them everywhere.

A tool that names a Planned operation is refused with `OPERATION_NOT_AVAILABLE`, and a tool on a connector with no Available operation at all is refused with `CONNECTOR_NOT_AVAILABLE`. This happens when you save a draft, publish, promote, and run.

A new operation on an engine the platform already has is a manifest. A new kind of engine is code. No API writes the catalog.

## The direction

The design this follows is ADR 0001, the connector framework, in `docs/architecture/decisions/0001-connector-framework.md`: engines in code, connector definitions as data. It describes more than is built today. Only the HTTP engine runs now.
