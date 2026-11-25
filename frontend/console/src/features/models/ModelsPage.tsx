/**
 * File: ModelsPage.tsx
 * Updated 2026-11-25 (polish part 3): the tabs are in the header band and read "Models | Keys | Usage" (the routing table first; General is now Keys, ids unchanged);
 * New route is in the band's top-right actions while the Models tab is active; the per-tab purpose line is gone.
 * Added 2026-11-12 (build-llm-provider-settings). Configure > Models: the tenant's LLM routing table (each
 * alias or complexity hint with its ordered fallback chain of provider, model id, context window and prices),
 * the "Require project keys" setting, the tenant default provider keys (write-only) and a tenant-wide usage
 * report. Switching the model behind an alias is one edit and one save (the PUT replaces the chain).
 * Gating: the route needs `llm.settings.manage`; every tenant-wide control also needs an Admin (`personas.manage`).
 * Without that, controls are hidden and a server 403 shows a read-only note (the server is the authority).
 * Updated 2026-11-13 (owner request): three tabs held in the URL (`?tab=`): General (Require project keys and the tenant
 * default keys), Routes (the routing table and New route) and Usage (only with `usage.view`).
 */
import { useCallback, useEffect, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { useClients } from "@/shared/api/ClientProvider";
import { ApiError } from "@/shared/api/errors";
import type {
  LlmRoute,
  RouteChainEntryInput,
  RouteKind,
  RouteList,
} from "@/shared/api/ILlmSettingsClient";
import {
  Alert,
  Button,
  EmptyState,
  PageHeader,
  Pager,
  ReadOnlyNote,
  Tabs,
  usePaging,
  type TabDef,
} from "@/shared/ui";
import { ConfirmDialog } from "@/shared/ui/ConfirmDialog";
import { IconEdit, IconModels, IconPlus, IconTrash } from "@/shared/ui/icons";
import { RouteDialog } from "./RouteDialog";
import { ProviderKeysPanel } from "./ProviderKeysPanel";
import { SecretHealthBadge } from "@/features/admin/secretHealth/SecretHealthBadge";
import { UsageReportView } from "./UsageReportView";
import { useLlmAccess } from "./useLlmAccess";

/** Formats a per-1K price, or a dash when unset. */
const price = (n: number | null): string => (n === null ? "—" : `$${n}`);

/**
 * The Models page.
 * @remarks
 * Steps:
 * 1. Load the routing table and the "require project keys" setting.
 * 2. Render each route as a table: its chain in fallback order, with Edit and Delete (Admins only). The routes are paged client-side with the shared Pager (the table is small and already loaded).
 * 3. Edit/New open the route dialog; Save PUTs (edit) or POSTs (create) and updates the list.
 * 4. Delete asks for confirmation, then DELETEs and removes the route.
 * 5. The setting toggle PUTs immediately and reverts on failure.
 * 6. Group everything into tabs: General (setting and tenant default keys), Routes, and Usage (only with `usage.view`).
 */
export function ModelsPage() {
  const { llmSettingsClient } = useClients();
  const { canManageTenant, canViewUsage } = useLlmAccess();
  const [data, setData] = useState<RouteList | null>(null);
  const routePaging = usePaging(data?.routes.length ?? 0, {
    paramPrefix: "routes-",
  });
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [requireKeys, setRequireKeys] = useState<boolean | null>(null);
  const [settingError, setSettingError] = useState<string | null>(null);
  const [editing, setEditing] = useState<LlmRoute | null>(null);
  const [creating, setCreating] = useState(false);
  const [searchParams] = useSearchParams();
  const [deleting, setDeleting] = useState<LlmRoute | null>(null);
  const [deleteBusy, setDeleteBusy] = useState(false);
  const [pageError, setPageError] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setData(await llmSettingsClient.listRoutes());
      try {
        setRequireKeys(
          (await llmSettingsClient.getSettings()).requireProjectKeys,
        );
      } catch {
        setRequireKeys(null);
      }
    } catch (e) {
      setError(
        e instanceof ApiError
          ? e
          : new ApiError("Failed to load the routing table.", null, "unknown"),
      );
    } finally {
      setLoading(false);
    }
  }, [llmSettingsClient]);

  useEffect(() => {
    void load();
  }, [load]);

  /** Saves a route (create or edit) and reloads the list; throws a displayable error. */
  async function saveRoute(
    kind: RouteKind,
    key: string,
    chain: RouteChainEntryInput[],
  ) {
    try {
      if (editing)
        await llmSettingsClient.putRoute(
          editing.routeKind,
          editing.routeKey,
          chain,
        );
      else await llmSettingsClient.createRoute(kind, key, chain);
    } catch (e) {
      if (e instanceof ApiError && e.status === 409)
        throw new Error(`A route named "${key}" already exists.`);
      if (e instanceof ApiError && e.kind === "forbidden")
        throw new Error("Only an Admin can change routes.");
      throw new Error(
        e instanceof ApiError ? e.message : "Could not save the route.",
      );
    }
    setEditing(null);
    setCreating(false);
    await load();
  }

  /** Deletes the confirmed route. */
  async function deleteRoute(route: LlmRoute) {
    setDeleteBusy(true);
    setPageError(null);
    try {
      await llmSettingsClient.deleteRoute(route.routeKind, route.routeKey);
      await load();
    } catch (e) {
      setPageError(
        `Could not delete the route: ${e instanceof ApiError ? e.message : "the request failed."}`,
      );
    } finally {
      setDeleteBusy(false);
      setDeleting(null);
    }
  }

  /** Flips "Require project keys" and reverts the checkbox if the server refuses. */
  async function toggleRequire(next: boolean) {
    setSettingError(null);
    const previous = requireKeys;
    setRequireKeys(next);
    try {
      await llmSettingsClient.putSettings(next);
    } catch (e) {
      setRequireKeys(previous);
      setSettingError(
        e instanceof ApiError && e.kind === "forbidden"
          ? "Only an Admin can change this setting."
          : "Could not change the setting.",
      );
    }
  }

  const forbidden = error?.kind === "forbidden";
  // Usage shows only for holders of usage.view (UX only; the server re-checks).
  const tabs: TabDef[] = [
    { id: "routes", label: "Models" },
    { id: "general", label: "Keys" },
    ...(canViewUsage ? [{ id: "usage", label: "Usage" }] : []),
  ];

  const rawTab = searchParams.get("tab");
  const active = tabs.some((t) => t.id === rawTab) ? rawTab : "routes";

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        help="models"
        title="Models"
        subtitle="Which models your agents may use, the keys behind them, and what they cost."
        actions={
          <>
            <SecretHealthBadge />
            {active === "routes" && canManageTenant && !forbidden && (
              <Button variant="primary" onClick={() => setCreating(true)}>
                <IconPlus size={16} />
                New route
              </Button>
            )}
          </>
        }
        tabs={<Tabs label="Model settings" tabs={tabs} urlParam="tab" />}
      />

      {!canManageTenant && (
        <ReadOnlyNote>
          You can view these settings, but changing them needs the Admin
          persona.
        </ReadOnlyNote>
      )}
      {pageError && <Alert tone="danger">{pageError}</Alert>}

      <div role="tabpanel" aria-label="Model settings">
        <div className="flex flex-col gap-6">
          {active === "general" && (
            <>
              <section
                aria-label="Project keys setting"
                className="flex flex-col gap-2"
              >
                <h2 className="font-display text-lg font-semibold text-ink">
                  Project keys
                </h2>
                <label className="flex items-center gap-2 text-sm text-ink">
                  <input
                    type="checkbox"
                    checked={requireKeys ?? false}
                    disabled={!canManageTenant || requireKeys === null}
                    onChange={(e) => void toggleRequire(e.target.checked)}
                  />
                  Require project keys
                </label>
                <p className="text-sm text-ink-soft">
                  When on, a project with no key of its own is refused; the
                  tenant default key is not used for it.
                </p>
                {settingError && <Alert tone="danger">{settingError}</Alert>}
              </section>

              <section
                aria-label="Tenant default keys"
                className="flex flex-col gap-2"
              >
                <h2 className="font-display text-lg font-semibold text-ink">
                  Tenant default keys
                </h2>
                <p className="text-sm text-ink-soft">
                  Used by a project that has no key of its own for a provider,
                  unless project keys are required.
                </p>
                <ProviderKeysPanel
                  scope={{ kind: "tenant" }}
                  canChange={canManageTenant}
                />
              </section>
            </>
          )}

          {active === "routes" && (
            <section aria-label="Routing table" className="flex flex-col gap-4">
              {forbidden && (
                <ReadOnlyNote>
                  The server does not allow you to view the tenant routing
                  table. Ask an Admin.
                </ReadOnlyNote>
              )}
              {error && !forbidden && (
                <Alert tone="danger">{error.message}</Alert>
              )}
              {loading && (
                <p className="text-sm text-ink-soft">Loading routes…</p>
              )}
              {!loading && !error && data && (
                <>
                  {data.routes.length === 0 && (
                    <EmptyState
                      icon={<IconModels size={28} />}
                      title="No routes yet"
                      description="Create a route to map an alias to a model."
                    />
                  )}
                  {routePaging.slice(data.routes).map((route) => (
                    <div
                      key={`${route.routeKind}/${route.routeKey}`}
                      className="table-card"
                    >
                      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-line px-3 py-2">
                        <div>
                          <span className="font-medium text-ink">
                            {route.routeKey}
                          </span>{" "}
                          <span className="text-xs text-ink-soft">
                            {route.routeKind === "Alias"
                              ? "Alias"
                              : "Complexity hint"}
                          </span>
                        </div>
                        {canManageTenant && (
                          <div className="flex gap-1">
                            <Button
                              size="sm"
                              aria-label={`Edit route ${route.routeKey}`}
                              onClick={() => setEditing(route)}
                            >
                              <IconEdit size={14} />
                              Edit
                            </Button>
                            <Button
                              size="sm"
                              variant="danger-text"
                              aria-label={`Delete route ${route.routeKey}`}
                              onClick={() => setDeleting(route)}
                            >
                              <IconTrash size={14} />
                              Delete
                            </Button>
                          </div>
                        )}
                      </div>
                      <table className="data-table">
                        <caption className="sr-only">{`Fallback chain for ${route.routeKey}`}</caption>
                        <thead>
                          <tr>
                            <th scope="col">Order</th>
                            <th scope="col">Provider</th>
                            <th scope="col">Model id</th>
                            <th scope="col" className="text-right">
                              Context window
                            </th>
                            <th scope="col" className="text-right">
                              In / 1K
                            </th>
                            <th scope="col" className="text-right">
                              Out / 1K
                            </th>
                            <th scope="col">Enabled</th>
                          </tr>
                        </thead>
                        <tbody>
                          {route.chain.map((c) => (
                            <tr
                              key={c.position}
                              className={
                                c.enabled ? undefined : "text-ink-muted"
                              }
                            >
                              <td>{c.position}</td>
                              <td>{c.providerId}</td>
                              <td className="font-mono">{c.modelId}</td>
                              <td className="text-right tabular-nums">
                                {c.contextWindowTokens?.toLocaleString() ?? "—"}
                              </td>
                              <td className="text-right tabular-nums">
                                {price(c.inputPricePer1KUsd)}
                              </td>
                              <td className="text-right tabular-nums">
                                {price(c.outputPricePer1KUsd)}
                              </td>
                              <td>{c.enabled ? "Yes" : "No"}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  ))}
                  <Pager paging={routePaging} label="Routes pages" />
                </>
              )}
            </section>
          )}

          {active === "usage" && canViewUsage && (
            <section aria-label="Tenant usage" className="flex flex-col gap-2">
              <p className="text-sm text-ink-soft">
                Tokens and cost across every project, by project and model.
              </p>
              <UsageReportView
                groupBy={["project", "model"]}
                label="Tenant usage by project and model"
              />
            </section>
          )}
        </div>
      </div>

      {(creating || editing) && (
        <RouteDialog
          route={editing}
          knownProviders={data?.knownProviders ?? []}
          onSave={saveRoute}
          onClose={() => {
            setCreating(false);
            setEditing(null);
          }}
        />
      )}
      {deleting && (
        <ConfirmDialog
          title="Delete route"
          confirmLabel="Delete"
          tone="danger"
          busy={deleteBusy}
          onConfirm={() => deleteRoute(deleting)}
          onCancel={() => setDeleting(null)}
        >
          Delete the route{" "}
          <strong className="text-ink">{deleting.routeKey}</strong>? Agents or
          workflows that use this{" "}
          {deleting.routeKind === "Alias" ? "alias" : "hint"} will be refused
          until it exists again.
        </ConfirmDialog>
      )}
    </div>
  );
}
