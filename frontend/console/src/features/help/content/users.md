# Users

The **Users** page lists the people in your tenant. It is for Admins only. It shows each person's name, email, personas and status, and it is where you give or take away a persona.

If you cannot see **Users** in the left navigation, you are not an Admin. If you open the address anyway, the server refuses and the page shows an error.

## Find a user

Type part of a name or email in **Search users**. The list narrows as you type. Email appears on this page, and Admins also see "name (email)" in the Assign and Revoke dialog on the Personas page.

## What the columns mean

- **Name** and **Email:** who the person is.
- **Personas:** the personas the person holds. See [Personas](/help/personas).
- **Status:** **Active** means the person holds at least one persona. **No persona** means they can sign in but can do nothing yet.

## Assign a persona

1. Find the person and select **Assign** on their row.
2. Choose the **Persona**. Personas the person already holds are not offered.
3. Select **Grant persona**. A message confirms **Persona granted**, and the row updates.

## Revoke a persona

1. Select **Revoke** on the person's row. It is off when they hold no persona.
2. Choose the persona to take away.
3. Select **Revoke persona**. The button is red because the change applies at once.

The tenant must always keep at least one Admin. If you try to revoke the last Admin, the dialog says so and nothing changes. Make someone else an Admin first.

If the server refuses a change, the dialog shows an error. It never shows success unless the server accepted the change.

## Access to projects is separate

A persona says what a person may do. Being a **member of a project** says which projects they can see. A person with no project membership sees no projects, except Admins, who see all. Add people to a project on its [Members tab](/help/projects#project-members).

## Long lists

Lists show 25 rows at a time. Under the table, choose 25, 50 or 100 rows per page, or use the first, previous, next and last buttons. The page is kept in the address, so Back returns you to it.

List pages share one layout: a white header with the page title, a one-line purpose and the main action at the top right, then the table on its own white card.
