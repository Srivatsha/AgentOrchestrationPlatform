# Import an API description

**Import** (Agent Hub > Connectors > Definitions) turns an API description you already have into a draft definition. You can upload a file or paste text. Text above 2 MiB is refused before it is sent.

## Supported formats

- **OpenAPI 3** in JSON or YAML.
- **Postman collection v2.1** in JSON.
- A **manifest** in JSON, such as one you exported from this page.

Choose the kind, or let the page suggest it.

## What you see after importing

The result is shown before you continue:
- **Hint**: the base URL and sign-in type found in the file. Use them when you create a [connection](/help/connections).
- **Skipped operations**: operations that could not be imported, each with the reason. Only reading operations (GET and HEAD) are imported.
- **Warnings**: things that were changed or dropped, such as example values.

The import creates a **draft**. Review it, then publish it as described in [Connector definitions](/help/connectors).

## If the file is refused

Each invalid path is listed with its message. A file that is too large is reported as such. Nothing is created when a file is refused.
