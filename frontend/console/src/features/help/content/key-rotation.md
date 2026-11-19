# Rotate secret keys (Admins)

Swyft keeps its encryption and signing keys in the approved vault, never in its own database or settings. Each of these keys is a **key set with two keys**, a primary and a secondary, like Azure storage keys: one key is **active** (it encrypts or signs new things) and both keys are **accepted** (anything made with either one still decrypts or verifies). That is what lets you replace a key with no restart and no downtime.

This page is for Admins. The work itself is done in the vault by whoever runs it for your organisation; Swyft shows you when a rotation is due and refuses any change that would break running work.

## Which keys rotate

- **LLM provider-key encryption key** (`llm/provider-kek-ring`): encrypts the provider API keys you save on the [Models](/help/models) page.
- **Artifact encryption key** (`artifacts/kek-ring`): encrypts files that runs store, such as downloaded documents.
- **User sign-in token key** (`auth/user-token-signing-key`): signs Console sign-in tokens.
- **Runner key pair** (`service-auth/runner-private-key` and `service-auth/runner-public-key`): the Agent Runner signs its calls to the Platform API with it.

## When Swyft asks you to rotate

Admins see a badge in the Models page header and a dot on **Configure > Models** in the left menu, on every page:

- **Key rotation needed (n)**, amber: a key set has only **one key** (add a second), or a key is older than the maximum age (90 days unless your operator changed it).
- **Key refresh refused (n)**, red: someone wrote a new version of a key set that breaks the rotation rules, so Swyft **kept the last good keys** and ignored the new version. Nothing stopped working.

Select the badge to see which key sets are affected and why. Key values, key ids and vault paths are never shown. The badge disappears when every key set is healthy. Swyft re-reads the vault every few minutes (5 by default), so a fix shows up after that, or straight away after a restart.

## The rotation, step by step

Each step is one new version of the key set in the vault, and each version raises its **generation** number by one. Do one step at a time and let it reach the services (a few minutes) before the next.

1. **Add a second key.** Write a version that keeps the current key, adds a new random key under a new id, leaves the current key active, and raises the generation. If the set had one key, the amber badge clears now. Nothing uses the new key yet.
2. **Make the new key active.** Write a version with the same two keys, the new key's id as active, and the generation raised. New encryption and signing use the new key; everything made with the old key still works, because the old key is still in the set.
3. **Move existing data onto the new key.** For the LLM key, your operator runs the Platform API maintenance command `--rotate-provider-keys`, which re-encrypts every saved provider key onto the active key and reports how many are left (it must reach 0). For artifacts, the Agent Runner's `--rewrap-artifact-keys` does the same. Sign-in tokens and Runner tokens need no move: wait until the longest token lifetime has passed.
4. **Retire the old key.** Write a version that removes the old key, adds a fresh random key under a new id as the new secondary, lists the old id as **retired**, keeps the active key, and raises the generation. The old key is gone for good.

Next time, start again at step 1 with the key that is not active.

Never retire a key while saved data still needs it: a provider key encrypted under a removed key can no longer be read, and you would have to enter it again.

## Why a change was refused

Swyft refuses a new version, keeps the last good keys and shows the red badge when the version:

- lowers the generation, or raises it by more than 1000;
- changes a key's material but keeps its id;
- makes a key active without raising the generation, or makes active a key that was not already in the set (add first, activate in the next step);
- marks the active key as retired, or brings back a key that was retired;
- drops a key without raising the generation and listing it as retired, or drops the key that was active;
- is not a valid key set, or holds a key the service cannot load.

To fix it, write a new version that follows the steps above. The badge clears once Swyft reads a good version, or when the vault is back on the version Swyft already accepted.

## On the development vault

On a developer machine running the local HashiCorp dev vault (`dev-services-up.ps1 -Vault`), the helper `scripts\dev-vault-rotate.ps1` performs each step for you and prints ids only:

- `-Step Show` prints the key ids, the active id, the generation and the retired list.
- `-Step Add`, then `-Step Activate`, then `-Step Rewrap` (LLM key only: re-encrypts saved provider keys), then `-Step Retire`.

`-Step Retire` refuses while any saved provider key is still encrypted under the key it would remove. The dev vault keeps everything in memory: after it restarts, run `dev-vault-seed.ps1` and `dev-vault-import-user-secrets.ps1` again before starting the services with `-Vault`.
