---
name: build-pdf-document-reading
description: Tier 10 (AP milestone) — extract text and tables from PDF documents held in the artifact store, so the Document Extractor agent can read invoices; OCR for scanned PDFs comes later.
---

# Build: PDF Document Reading

## Order and depth
- **AP milestone** (owner, 2026-11-18): after `build-email-intake` (or alongside it if no files are shared), before the agent contracts.
- Security depth: **threat note** (parsing untrusted files). Run by the **Backend Architect**. Builder: **Backend Dev**. **Security Engineer** and **QA Engineer**. At most two revision cycles.

## Deliverables
1. **A "read document" built-in operation**, usable as a tool and through the Run tool step: input is an artifact ref (PDF); output is the text by page, simple table detection where feasible, page count and metadata.
2. **Parsing library choice:**
   - one maintained, permissively licensed .NET PDF text library, pinned, behind one adapter project so it can be replaced (owner: avoid hard-to-replace libraries; report the licence and why it was chosen);
   - no native binaries if avoidable.
3. **Safety:**
   - size and page caps;
   - a parse timeout;
   - runs in the Runner (execution zone);
   - no JavaScript or embedded file execution;
   - text output size-capped, with large output going to the artifact store.
4. **Scanned PDFs:** detect "no text layer" and return a clear `NEEDS_OCR` result. OCR is a later chunk.
5. Help page section in the Document Extractor guidance.

## Definition of done
- Fixture tests: generated invoices (from the demo lab), multi-page, tables, encrypted or invalid PDFs, a huge file, a scanned (image-only) PDF returning `NEEDS_OCR`.
- The full AgentRunner suite plus touched suites pass. Security sign-off.

## Isolation
- Branch `feat/pdf-reading`, worktree `C:\wt\pdf`, own scratch database, ports 67xx. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Owner tests on side ports against `AgentPlatformOwnerTest`.
