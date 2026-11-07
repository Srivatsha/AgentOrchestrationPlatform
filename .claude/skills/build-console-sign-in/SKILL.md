---
name: build-console-sign-in
description: Tier 7 — real Console sign-in through OIDC, session restore after refresh, and removal of the dev token issuer.
---

# Build: Console Sign-In

## Tier & dependencies
- Tier: 7
- Depends on: `build-identity-provider`, `build-console-ui`
- Blocks: nothing currently planned

## Source of truth
- `planning/component-technical-specification.md` §§1, 20, and 23

## Deliverables
- [ ] `IAuthClient` over a generic OIDC library, using Authorization Code with PKCE
- [ ] Silent session restore after refresh, and a clear expired-session state
- [ ] `DevAuthController`, `DevTokenIssuer`, `devAuthClient.ts`, and the dev login form removed
- [ ] The symmetric `SigningKeyBase64` setting removed
- [ ] Tests sign their own tokens instead of using the dev issuer

## Definition of done
- [ ] Component tests mock `IAuthClient`
- [ ] A browser test covers sign-in, refresh, and sign-out against real local Keycloak
- [ ] A test confirms access tokens stay out of `localStorage`
- [ ] No dev token path is reachable in any deployed configuration
- [ ] Full backend and Console test suites pass

## Do not
- Do not reference Keycloak in Console code
- Do not store tokens in `localStorage`
