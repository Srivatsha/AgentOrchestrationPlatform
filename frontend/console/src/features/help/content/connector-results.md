# Results and artifacts

A tool that uses a [connection](/help/connections) can return many records. The platform limits what the model sees.

## The 1,000-record cap

A call returns at most the **Max records per call** of its connection, never more than **1,000**. A tool may set a lower cap in the tool editor, never a higher one. When more records existed, the result says `truncated`, so an agent knows it saw part of the data.

## Artifacts

A large result is written to an **artifact**: a file kept by the platform. The step shows a short summary, a sample and an `artifactId`. In a step's details, an output with an artifact shows **Download full result**. You need permission to download artifacts; without it, the page says so. If an artifact is not available, the message does not say whether it expired or is outside your access.

An agent can read an artifact back with the `read_artifact` tool, a page at a time. The model never reads the store directly.

## Retention

Artifacts are deleted with their run, and also when **retention** ends. Tenant Admins set the retention (1 to 365 days) in **Configure > Connections** (at the bottom of the Connections tab), under **Artifact retention**. It applies to every project in the tenant. Lowering it makes older artifacts unreadable straight away; they are then purged.
