# Data Fetcher

The Data Fetcher answers a request for data by reading from your approved SQL Server connections. It uses only read tools, never changes data, and says plainly when it did not find what you asked for. Copy it from [Start from a template](/help/start-from-a-template).

## What it does

You give it a question, and optionally some parameters and a row limit. It looks at the tables you chose on the connection, calls the read tools for them, and returns what it found. It does not guess: when a lookup returns nothing, `found` is false and the notes say what was searched.

## What it needs

An **approved SQL Server connection** (it has an active revision and a published definition) with the tables you want to read chosen in the connection wizard. See [Connect a database](/help/connect-a-database). You can choose from **1 to 5** connections when you use the template. Documents and files are not part of this template: the files engine is not built yet.

When you use the template, the platform adds **every read operation** of each chosen connection's definition as a tool. Nothing else is added.

## Input

| Field | Meaning |
| --- | --- |
| `question` | What you want to know, in plain words. Required. |
| `parameters` | Values the question refers to, for example `{"poNumber":"PO-100001"}`. |
| `maxRows` | The most rows to return. |

## Output

`found` says whether the data was found. `tables` lists the rows returned, per table. `notes` holds anything the caller should know, for example that a table was empty. The template follows the envelope in [Agent contracts](/help/agent-contracts).

## Limits

12 iterations, 64,000 context tokens, 4 tool calls per response and 16 per run step. You can change these when you use the template.

## Use it

1. Open **Build > Agent Hub > Templates**, choose **Use template** on Data Fetcher, and pick a model alias.
2. Choose the connection or connections to read from. Only approved SQL Server connections are listed.
3. Choose **Create draft agent**. Nothing is published. Tools that already exist for the same connection and operation are reused. Otherwise a **draft** tool is created.
4. **Publish the tools.** A draft tool cannot run. Where the rules say a second person must publish, someone other than the maker publishes it. See [Agent Hub](/help/agent-hub).
5. Add the published tools to the agent draft if the result lists them as not added yet, check the alias, and publish the agent.

## Worked example: the demo lab ERP

The demo lab ships a small ERP database, `DemoLabErp`. To look up a purchase order and its receipts:

1. Create a SQL Server connection to `DemoLabErp` with the read scope `db-read`, and choose the tables `erp.PurchaseOrders` and `erp.GoodsReceipts` in the wizard. Approve it. See [Connect a database](/help/connect-a-database).
2. Use the Data Fetcher template and choose that connection. The read tools for the two tables are created as drafts. Publish them.
3. Run the agent with this input:

```json
{
  "question": "Find purchase order PO-100001 and its goods receipts.",
  "parameters": { "poNumber": "PO-100001" },
  "maxRows": 20
}
```

The agent reads the purchase order from `erp.PurchaseOrders` and its receipts from `erp.GoodsReceipts` and returns them under `tables`. The [Validator](/help/template-validator) can then take them as its `reference`.

## If it is refused

Nothing is created when a choice is refused. The message names the problem: a connection of the wrong kind, a connection that is not approved or is archived, an operation the connection does not offer, no connection chosen, or too many.
