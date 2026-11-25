# Personas

A **persona** is a named set of permissions, such as Approver or Viewer. A user gets what their personas allow, and the Console shows only what you are allowed to do. This page lists the personas in your tenant, what each grants and, for Admins, who holds each one. Any signed-in user can look at the list. Assigning and revoking needs the permission to manage personas. The [Users](/help/users) page is the other place to do it.

The server is the authority. The Console hides what you cannot do as a convenience, and the server checks every request again, so a change to your personas applies on your next request. The Console reads your permissions when you sign in, so you may need to sign in again before it shows buttons you have just been given.

## The personas list

Each card shows a persona's name and the permission codes it grants. Admins also see **Held by**, the names of the people who hold it, or **Nobody**. Emails are not shown here. If the holders cannot be loaded, the page says so instead of showing **Nobody**. The [glossary](/help/glossary#permissions) explains each code.

The personas a tenant starts with are Admin, Project Owner, Author, Approver and Viewer. See [Getting started](/help/getting-started#personas-and-what-each-can-do) for what each can do.

## Permissions for AI settings

Two permissions control the AI model settings. **llm.settings.manage** opens [Models](/help/models) and lets you set or delete AI provider keys: Admins for the whole tenant, Project Owners for their own projects. Changing the routing table and the tenant's default keys also needs the Admin persona. **usage.view** shows AI usage (tokens and cost) on a project's Usage tab and on Models. Admins and Project Owners (for their own projects) hold both.

## Assign a persona

If you hold the permission to manage personas, **Assign persona** is shown.

1. Select **Assign persona**.
2. Choose the **User** by name. The list shows name and email.
3. Choose the **Persona**.
4. Select **Grant persona**. A message confirms **Persona granted**.

## Revoke a persona

1. Select **Revoke persona**.
2. Choose the user, then choose the persona to take away. Only personas that user holds are offered.
3. Select **Revoke persona** in the dialog. The button is the red one, because the change takes effect immediately.

The server refuses a change it does not allow, and the dialog shows its message. If you are not allowed, it says so. If the person is the **last Admin**, it says the tenant must keep at least one Admin, and nothing changes.

## Take care

Personas are the most sensitive setting in the Console. The page carries a reminder: every grant and revoke is validated by the real server-side permission model, not by the page.

## If you do not see the buttons

The page shows a read-only note: you can view personas, but yours do not allow assigning or revoking them. Ask an Admin.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
