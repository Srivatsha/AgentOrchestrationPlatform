# How to update the docs

This page is for people who change the Console. The guide is Markdown in the repository, shown by the Console itself at `/help`. There is no separate site to publish.

## Where the files are

- Pages live in `frontend/console/src/features/help/content/`, one Markdown file per page.
- `frontend/console/src/features/help/guide.ts` lists the pages: each entry has a URL slug, the nav group it sits under, and its file. The page title is its first `#` heading. The contents and search are built from the `##` and `###` headings.

## Change a page

1. Edit the Markdown file.
2. Keep each heading unique within its page. A heading's link is made from its text, so `## Cancel` is reached at `/help/runs#cancel`. Renaming a heading changes its link, so check anything that links to it.
3. Link to other pages with an absolute path, such as `[Runs](/help/runs)` or `[Cancel](/help/runs#cancel)`.
4. Run the Console tests from `frontend/console` with `npx vitest run --root .`. A test checks that every page has a title, that heading links are unique, and that no raw HTML is needed.

## Add a page

1. Create the Markdown file in `src/features/help/content/`, starting with a `#` title.
2. Import it in `guide.ts` with `?raw` and add one entry to the page list.
3. If the page belongs to a Console area, give that area's `PageHeader` a `help="your-slug"` so its **?** link opens the page.

## What you may write

- Describe only what the Console does today. If a feature is planned but not built, leave it out of the guide. Mention "coming later" only where the owner has approved that work.
- Raw HTML is not rendered. Use Markdown only.
- Never put secrets, real tenant IDs or internal host names in examples.
- Write for the person using the page: what it is for, the steps, and what each status or message means.

## Keep it in step with the product

A change that alters what a user sees or can do updates its guide page in the same change. Reviewers check this, along with the status document.

## Pointing Help at another site

By default the user menu's Help item and the footer Docs link open this guide. To send both to an external site instead, set `VITE_DOCS_URL` in the build environment. Leave it empty or unset to use the guide.
