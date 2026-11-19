# Connect a database / approved queries

The **Relational engine** lets an agent read from a company database through tools that an owner has approved. **SQL Server is the only database it supports today.** It is built for reading: every call is a single read that cannot change data.

> **Database connections are added with the [connection wizard](/help/add-a-connection)** (Agent Hub > Connectors > Connections > + Add connection). The **SQL Server** card is available when the SQL Server engine is enabled for your platform; until then it shows **Coming soon**, and the connection details are set up by the platform team. This page explains how the engine behaves so you know what to expect.

## What a call can do

A call is a single **SELECT**. The engine checks the text before it reaches the database, and refuses anything else, including:
- more than one statement, and comments;
- inserts, updates, deletes, schema changes, stored procedures and anything that runs commands;
- reads of system catalogs and of other databases or linked servers;
- `SELECT *` (columns are always named);
- names written in an unusual way (non-ASCII letters, or spaces at the start or end of a quoted name).

A refused call never reaches the database. As a second guard, every call runs inside a transaction that is always rolled back.

## The login

The platform signs in to your database with a login. Use a **read-only login**: one that can read the tables you approve and nothing more. The engine cannot make a login safer than it is.
- **Development only:** integrated (Windows) security may be used on a developer machine. It is refused everywhere else.
- **Elsewhere:** logins are delivered by the Credential Broker. That arrives with the credentials work, and the secret is never entered in the Console or shown.

## Approved queries

An **approved query** is a SELECT written and reviewed in advance, with named, typed **parameters**.
- Values are **bound parameters**. They are sent as values and never pasted into the text, so a hostile value cannot change the query.
- A call returns at most **1,000 records**. When more exist, the result says it is **truncated**.
- A large result is not placed in the run itself: it goes to the **artifact store**, and the step carries a pointer to it. See [Results and artifacts](/help/connector-results).
- Columns marked **sensitive** in the definition are masked in logs and step details.

## Introspection

**Introspection** reads the structure of the database (tables and columns, never row data) and **proposes a draft** definition for a person to review. A draft is **never published automatically**: someone with publish rights reviews and publishes it, and the author cannot publish their own draft.

## Test connection

**Test connection** checks that the platform can sign in and reach the database. It also **warns when the login can write**, so you can replace it with a read-only one. The test does not change anything.

## Limits today

- SQL Server only.
- The wizard's SQL Server form, test and table discovery arrive when the SQL Server engine is enabled; until then there is no Console save or publish path for Relational definitions.
- Integrated security is for Development only; Broker-delivered logins come with the credentials work.
