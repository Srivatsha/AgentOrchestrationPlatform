# Connect a database / approved queries

The **Relational engine** lets an agent read from a company database through tools that an owner has approved. **SQL Server is the only database it supports today.** It is built for reading: every call is a single read that cannot change data.

> **Database connections are added with the [connection wizard](/help/add-a-connection)** (Configure > Connections > + Add connection > **SQL Server**). You fill in the server, port, database, encryption and query cost limit, pick the read-only login by name, **Test**, **Discover** the tables and views to offer, and submit for one approval. The card shows **Coming soon** until your platform's test runner offers the SQL Server engine. This page explains how the engine behaves so you know what to expect.

## What a call can do

A call is a single **SELECT**. The engine checks the text before it reaches the database, and refuses anything else, including:
- more than one statement, and comments;
- inserts, updates, deletes, schema changes, stored procedures and anything that runs commands;
- reads of system catalogs and of other databases or linked servers;
- `SELECT *` (columns are always named);
- names written in an unusual way (non-ASCII letters, or spaces at the start or end of a quoted name).

A refused call never reaches the database. As a second guard, every call runs inside a transaction that is always rolled back.

## The login

**Two logins must be read-only:** the connection's own login, and each project's login on a project link. Approving a link whose login can change data is refused until a DBA provides a read-only login and the approver checks it again (see [Project connections](/help/project-connections#the-projects-login-must-be-read-only)).

The platform signs in to your database with a login. Use a **read-only login**: one that can read the tables you approve and nothing more. The engine cannot make a login safer than it is. **A read-only login is required for queries:** approval of a connection that adds or changes a query is **refused** while the login can change data or has not been checked (the approver is told to ask the DBA for a read-only login and check it again). Queries are read-only anyway: every insert, update, delete, schema change, EXEC and SELECT INTO is refused when you save, at approval, in a test run and at run time, and every call runs in a transaction that is always rolled back. The login is the last wall, not the only one.
- **Development only:** integrated (Windows) security may be used on a developer machine. It is refused everywhere else.
- **Elsewhere:** the login is stored in the vault and delivered by the Credential Broker for each call. In the wizard you pick it by name; the secret is never entered in the Console or shown. It is sent only to the server of a connection a second person approved, and only to that server. On a draft, **Run test** submits it first so you can try it before approval (see [Add a connection](/help/add-a-connection#where-a-credential-goes)). Cloud metadata, link-local and the platform's own addresses are always refused, and loopback (`localhost`) is allowed in Development only.

## Approved queries

You write a query in the connection's **Data** tab (**+ Write a query**), test-run it with the connection's approved login and submit it with the connection; a second person approves it. See [Connections](/help/connections#data-tables-views-and-queries-sql-server).

An **approved query** is a SELECT written and reviewed in advance, with named, typed **parameters**.
- Values are **bound parameters**. They are sent as values and never pasted into the text, so a hostile value cannot change the query.
- A call returns at most **1,000 records**. When more exist, the result says it is **truncated**.
- A large result is not placed in the run itself: it goes to the **artifact store**, and the step carries a pointer to it. See [Results and artifacts](/help/connector-results).
- Columns marked **sensitive** in the definition are masked in logs and step details.
- A **test run** in the query editor returns at most 10 rows, cuts long values, and keeps them 15 minutes for the person who ran it; the platform records that a test ran, with a fingerprint of the query, never its text, values or rows.
- **Removing a query** stops new tools and new links from using it. Tools already pinned to an earlier version, and links that picked it, keep running it until you archive the tool or change the links.

## Introspection

**Introspection** reads the structure of the database (tables and columns, never row data). In the wizard it is the **Discover** step: it lists the tables and views the login can read, you tick the ones to offer, and the wizard builds the draft definition from your ticks. The draft is **never published automatically**: a second person with publish rights approves the connection and its definition together, and the author cannot approve their own.

## Test connection

**Test connection** (the wizard's Test step and the connection's Test tab) checks that the platform can sign in and reach the database, and says in plain words what went wrong if it cannot. It also **warns when the login has more rights than it needs** (it can write, change the structure, run stored procedures, is a server administrator, or can reach other databases), so you can replace it with a read-only one. The test does not change anything.

## Query cost limit

By default the engine refuses queries the server estimates as very expensive. A connection can set its own limit (**Custom**, 1 to 10,000) or turn the limit **Off**. Either is part of the connection's revision: the approver sees it, highlighted when it is Off, and a second person approves it.

## Limits today

- SQL Server only.
- Details of a revision are frozen once it is submitted or approved.
- Integrated security is for Development only; elsewhere the login comes from the vault through the Credential Broker.
