/**
 * File: ToolEditor.tsx
 * Added 2026-11-13 (build-library-console). The Agent Hub's tool detail and editor: the connector (chosen from the
 * connector catalog), the operation settings and the input schema (both JSON, checked in the browser first), the
 * side effect, and the credential POINTER (a target type and a scope NAME, never a value: this screen has no field
 * that could hold a secret and shows none). It also lists the version history, compares two versions, saves a draft,
 * publishes it (with the row-version `If-Match` flow and the maker-checker message) and offers Archive and
 * Unarchive to holders of `tools.archive` only. Tools have no owner on the server, so none is shown here.
 * Updated 2026-11-14 (build-connector-operations-catalog): after the connector, an operation picker (from the operations
 * catalog) names what the tool does. Choosing one pre-fills the input schema (without the platform-only
 * `x-operationConfigSchema` keyword), the side effect and a hint for the operation settings. A Planned operation is
 * listed but disabled, and the server's OPERATION_NOT_AVAILABLE refusal is worded plainly (see publishErrors.ts).
 * An existing HttpApi tool with no stored operation shows the default, `request`.
 * Updated 2026-11-15 (owner): users never set the side effect. There is no field for it; the value sent to the API is
 * derived from the chosen (or default) operation, and falls back to the stored value when the connector has no
 * catalog operation. Write tools show "Changes data" and a publish line saying a second person must publish.
 * Updated 2026-11-18 (build-connector-framework): a second path, "Connection from a definition": connection, then an operation of its
 * published definition version, then an optional lower record cap. Saving sends the pin fields (definition version, connection,
 * operation key, cap) with the connection's credential NAMES and no operation key of the built-in path. Versions that cannot
 * run say why in plain words (`definitionRefusalCode`). The built-in connector path is unchanged.
 * Updated 2026-11-19 (build-browser-engine): a connection with the Browser engine makes a browser tool. The operation comes
 * from the BrowserAutomation catalog, type_into can use secure text from a Credential asset (saved as the
 * fixed `secureTextRef`: an asset NAME and a field, never a value), and the closed schema the model gets is shown read-only
 * in place of the free-text input schema (the server derives the saved one).
 * Updated 2026-11-25 (build-destination-simplification): `secureTextRef` names a Credential asset (`{ credentialAsset, field }`), picked from
 * the assets of the tool's project or shared, replacing the connection's credential scope; using it needs a second person to publish.
 * Updated 2026-11-20 (build-console-polish): short cards (what the tool does, what the model can send as a field list, settings,
 * credential by name) under ONE status line, a sticky Save draft / Publish bar with real enabled, disabled-with-reason and busy
 * states, and the input schema as JSON text under a collapsed Advanced section; version history, comparison and where-used are
 * collapsed. Permissions, the maker-checker note, the publish confirmation and the credential-by-name rule are unchanged.
 * Updated 2026-11-20 (build-console-polish part 2a): the tool is a page of its own (shared DetailPageLayout, same as the agent page): breadcrumb
 * Agent Hub / Tools / name, a white header with the title, a status chip, a one-line subtitle, Archive / Save draft / Publish at the top right
 * (real enabled, disabled-with-hidden-reason and busy states), underline section tabs (Basics, Input, Settings, Advanced), one quiet info line and
 * a Details card (tool id, project, published version, used by). No floating action bar. Rules, wording of safety notes and the archive confirm unchanged.
 */
import { useCallback, useMemo, useRef, useState, type ReactNode } from "react";
import { useSearchParams } from "react-router-dom";
import { useClients } from "@/shared/api/ClientProvider";
import type { ConnectorOperation } from "@/shared/api/IConnectorOperationsClient";
import { pickableOperations } from "@/shared/api/pickableOperation";
import { SELF_APPROVED_TEXT, isSelfApproved, useRequireSecondPerson } from "@/shared/hooks/useApprovalRule";
import {
  ChangesDataBadge,
  OperationRiskBadge,
  OperationStatusBadge,
} from "./OperationBadges";
import { configHintOf, prefillInputSchema } from "./operationSchema";
import type {
  ToolDetail,
  ToolDraftInput,
  ToolSideEffect,
  ToolVersionDefinition,
} from "@/shared/api/IToolCatalogClient";
import { SchemaEditor } from "@/shared/schema/SchemaEditor";
import {
  Alert,
  Breadcrumbs,
  Button,
  CollapsibleSection,
  DetailPageLayout,
  DetailsCard,
  GuardedButton,
  Section,
  publishBlockedReason,
  saveBlockedReason,
  versionChip,
  type BreadcrumbItem,
  type TabDef,
} from "@/shared/ui";
import { ConfirmDialog } from "@/shared/ui/ConfirmDialog";
import { IconAgentHub } from "@/shared/ui/icons";
import { HubLoadNotice, ProjectCell, StatusPill } from "./HubParts";
import { ToolArchiveControls } from "./ToolArchiveControls";
import { ToolUsagePanel } from "./UsagePanels";
import { definitionRefusalMessage } from "./connectors/definitionRefusal";
import {
  BROWSER_CONNECTOR_TYPE,
  BROWSER_ENGINE,
  SECURE_TEXT_REF_NAME,
  secureTextRefFromJson,
} from "./connectors/browserTool";
import {
  DefinitionToolSection,
  fixedRowsFromJson,
  fixedRowsToObject,
  validateFixed,
  validatePin,
  type PinValues,
} from "./connectors/DefinitionToolSection";
import { DiffText, FieldChangeList, VersionCompare } from "./VersionCompare";
import { diffLines, toolFieldChanges } from "./versionDiff";
import { describeCatalogFailure, type CatalogFailure } from "./publishErrors";
import { useAgentHubAccess } from "./useAgentHubAccess";
import { useHubLoad } from "./useHubLoad";

/** The editable form of a tool's working copy. */
interface ToolForm {
  /** `builtin` picks a connector and operation from the platform catalog; `definition` pins a connection and a definition operation. */
  mode: "builtin" | "definition";
  pin: PinValues;
  connectorType: string;
  /** The chosen operation key; empty means the connector's default (the server treats a missing key that way). */
  connectorOperationKey: string;
  operationConfigJson: string;
  inputSchemaJson: string;
  sideEffect: ToolSideEffect;
  credentialTargetType: string;
  credentialScopeName: string;
}

/** Starting values for a tool with no version yet. */
const EMPTY_PIN: PinValues = {
  connectionId: "",
  definitionVersionId: "",
  operationKey: "",
  maxRecords: "",
  credentialTargetType: "",
  credentialScopeName: "",
  fixed: [],
  engine: "",
  secureField: "",
  secureAsset: "",
};

const DEFAULT_FORM: ToolForm = {
  mode: "builtin",
  pin: EMPTY_PIN,
  connectorType: "",
  connectorOperationKey: "",
  operationConfigJson: "{}",
  inputSchemaJson: '{\n  "type": "object",\n  "properties": {}\n}',
  sideEffect: "ReadOnly",
  credentialTargetType: "",
  credentialScopeName: "",
};

/** Letters, digits and . _ : / - : the server's pointer shape for a target type and a scope name. */
const POINTER = /^[A-Za-z0-9._:/-]+$/;

/**
 * Gets the operation a connector uses when a tool names none (mirrors the server's ConnectorOperationRule).
 * @param connectorType The connector type.
 * @returns `request` for HttpApi; an empty string for every other connector (they have no default operation).
 */
function defaultOperationKey(connectorType: string): string {
  return connectorType === "HttpApi" ? "request" : "";
}

/**
 * Builds the form from a version.
 * @param v The version to copy, or undefined for a brand-new tool.
 * @returns The form values.
 */
function formFrom(v: ToolVersionDefinition | undefined): ToolForm {
  if (!v) return DEFAULT_FORM;
  return {
    mode: v.isDefinitionBacked ? "definition" : "builtin",
    pin: {
      connectionId: v.connectionId ?? "",
      definitionVersionId: v.connectorDefinitionVersionId ?? "",
      operationKey: v.definitionOperationKey ?? "",
      maxRecords:
        v.maxRecordsPerCall != null ? String(v.maxRecordsPerCall) : "",
      credentialTargetType: v.credentialTargetType ?? "",
      credentialScopeName: v.credentialScopeName ?? "",
      fixed: fixedRowsFromJson(v.fixedParametersJson),
      engine: v.connectorType === BROWSER_CONNECTOR_TYPE ? BROWSER_ENGINE : "",
      secureField: secureTextRefFromJson(v.fixedParametersJson)?.field ?? "",
      secureAsset: secureTextRefFromJson(v.fixedParametersJson)?.credentialAsset ?? "",
    },
    connectorType: v.connectorType,
    connectorOperationKey:
      v.connectorOperationKey ?? v.effectiveOperationKey ?? "",
    operationConfigJson: v.operationConfigJson,
    inputSchemaJson: v.inputSchemaJson,
    sideEffect: v.sideEffect,
    credentialTargetType: v.credentialTargetType ?? "",
    credentialScopeName: v.credentialScopeName ?? "",
  };
}

/**
 * Checks that a text is a JSON object.
 * @param text The text typed by the user.
 * @returns True when it parses to a non-null, non-array object.
 */
export function isJsonObject(text: string): boolean {
  try {
    const parsed: unknown = JSON.parse(text);
    return (
      typeof parsed === "object" && parsed !== null && !Array.isArray(parsed)
    );
  } catch {
    return false;
  }
}

/**
 * Checks the form so the user hears about a problem before a round trip (the server re-checks everything).
 * @param f The form.
 * @param operation The catalog entry of the chosen operation, when it is known.
 * @returns Problems; empty when the form can be saved.
 */
function validateForm(f: ToolForm, operation?: ConnectorOperation): string[] {
  const problems: string[] = [];
  if (f.mode === "definition") {
    problems.push(...validatePin(f.pin));
    problems.push(...validateFixed(f.pin.fixed, []));
    if (!isJsonObject(f.inputSchemaJson))
      problems.push("Input schema must be valid JSON describing an object.");
    return problems;
  }
  if (f.connectorType.trim() === "") problems.push("Choose a connector.");
  if (operation?.status === "Planned")
    problems.push(
      `The operation "${operation.displayName}" is Planned: it is described only and cannot run yet. Choose an Available operation.`,
    );
  if (!isJsonObject(f.operationConfigJson))
    problems.push(
      "Operation settings must be valid JSON describing an object, for example {}.",
    );
  if (!isJsonObject(f.inputSchemaJson))
    problems.push("Input schema must be valid JSON describing an object.");
  const hasTarget = f.credentialTargetType.trim() !== "";
  const hasScope = f.credentialScopeName.trim() !== "";
  if (hasTarget !== hasScope)
    problems.push(
      "Credential target type and credential scope name must both be filled in, or both left empty.",
    );
  if (
    hasTarget &&
    hasScope &&
    (!POINTER.test(f.credentialTargetType.trim()) ||
      !POINTER.test(f.credentialScopeName.trim()))
  ) {
    problems.push(
      "Credential names may use letters, digits and . _ : / - only.",
    );
  }
  return problems;
}

/**
 * Converts the form to the save-draft payload: names only, never a credential value.
 * @param f A form that passed `validateForm`.
 * @returns The draft input; empty credential names become null.
 */
function toDraft(f: ToolForm): ToolDraftInput {
  if (f.mode === "definition") {
    // The definition path: exactly the pin fields, the connection's credential names and fixed built-in fields. No operation key, no side effect choice.
    // A browser tool adds the secure reference (a Credential asset NAME and a field) to the fixed parameters; never a value, never chosen by the model.
    const fixedValues = fixedRowsToObject(f.pin.fixed);
    const secureRef =
      f.pin.engine === BROWSER_ENGINE && f.pin.secureField
        ? {
            credentialAsset: f.pin.secureAsset ?? "",
            field: f.pin.secureField,
          }
        : undefined;
    const fixedAll =
      fixedValues || secureRef
        ? {
            ...(fixedValues ?? {}),
            ...(secureRef ? { [SECURE_TEXT_REF_NAME]: secureRef } : {}),
          }
        : undefined;
    return {
      connectorType:
        f.pin.engine === BROWSER_ENGINE ? BROWSER_CONNECTOR_TYPE : "HttpApi",
      operationConfigJson: "{}",
      inputSchemaJson: f.inputSchemaJson,
      sideEffect: "ReadOnly",
      credentialTargetType:
        f.pin.credentialTargetType === "" ? null : f.pin.credentialTargetType,
      credentialScopeName:
        f.pin.credentialScopeName === "" ? null : f.pin.credentialScopeName,
      connectorDefinitionVersionId: f.pin.definitionVersionId,
      connectionId: f.pin.connectionId,
      definitionOperationKey: f.pin.operationKey,
      ...(f.pin.maxRecords.trim() === ""
        ? {}
        : { maxRecordsPerCall: Number(f.pin.maxRecords) }),
      ...(fixedAll ? { fixedParameters: fixedAll } : {}),
    };
  }
  return {
    connectorType: f.connectorType.trim(),
    operationConfigJson: f.operationConfigJson,
    inputSchemaJson: f.inputSchemaJson,
    sideEffect: f.sideEffect,
    credentialTargetType:
      f.credentialTargetType.trim() === ""
        ? null
        : f.credentialTargetType.trim(),
    credentialScopeName:
      f.credentialScopeName.trim() === "" ? null : f.credentialScopeName.trim(),
    // An empty key is left out: the server then uses the connector's default operation.
    ...(f.connectorOperationKey.trim() === ""
      ? {}
      : { connectorOperationKey: f.connectorOperationKey.trim() }),
  };
}

/** The linked breadcrumb steps: Agent Hub / Tools. Both go back to the tools list (the page's own URL minus `?tool=`). */
function toolCrumbs(params: URLSearchParams): BreadcrumbItem[] {
  const next = new URLSearchParams(params);
  next.delete("tool");
  const to = { search: next.toString() ? `?${next.toString()}` : "" };
  return [
    { label: "Agent Hub", to, icon: <IconAgentHub size={16} /> },
    { label: "Tools", to },
  ];
}

/**
 * The tool editor page: it IS the page while a tool is open (no hub tabs or page header above it).
 * @param props The tool to edit. `onBack` is accepted for the hub's contract; going back is the breadcrumb's links (the page's own URL minus `?tool=`).
 * @returns Loading, error or forbidden notices under a breadcrumb, or the full page: header, tabs and two-column body.
 * @remarks
 * Steps:
 * 1. Load the tool with every version (works for an archived tool).
 * 2. Hold the success notice and the last failure here so they survive the reload that follows a save, publish or 409.
 * 3. Until the tool is loaded show the breadcrumb and the load notice; then render the form keyed by what the server holds, so a reload resets it to the truth. While a reload runs the previous tool stays on screen.
 */
export function ToolEditor({ toolId }: { toolId: string; onBack?(): void }) {
  const { toolCatalogClient } = useClients();
  const { state, reload } = useHubLoad(
    () => toolCatalogClient.getTool(toolId),
    [toolCatalogClient, toolId],
  );
  const [params] = useSearchParams();
  const [notice, setNotice] = useState<string | null>(null);
  const [failure, setFailure] = useState<CatalogFailure | null>(null);
  const lastData = useRef<ToolDetail | null>(null);

  const notices = (
    <>
      {notice && <Alert tone="success">{notice}</Alert>}
      {failure && (
        <Alert tone="danger" title="Not done">
          <span>{failure.message}</span>
          {failure.reload && (
            <Button
              size="sm"
              className="ml-2"
              onClick={() => {
                setFailure(null);
                reload();
              }}
            >
              Reload
            </Button>
          )}
        </Alert>
      )}
    </>
  );

  // While a reload is in flight keep showing the tool that was loaded (no flash of an empty page after a save); an error replaces it.
  const data =
    state.status === "ready"
      ? state.data
      : state.status === "loading" && lastData.current?.tool.toolId === toolId
        ? lastData.current
        : null;
  lastData.current = data;
  if (!data) {
    return (
      <div className="flex flex-col gap-4">
        <Breadcrumbs items={toolCrumbs(params)} />
        {notices}
        <HubLoadNotice
          loading={state.status === "loading"}
          error={state.status === "error" ? state.error : null}
          noun="this tool"
          onRetry={reload}
        />
      </div>
    );
  }
  return (
    <ToolFormBody
      key={`${data.versions.map((v) => `${v.toolVersionId}:${v.rowVersion}:${v.status}`).join("|")}:${data.tool.isArchived}`}
      detail={data}
      notices={notices}
      onChanged={(message) => {
        setFailure(null);
        setNotice(message);
        reload();
      }}
      onFailure={(f) => {
        setNotice(null);
        setFailure(f);
      }}
    />
  );
}

/**
 * The editable part of the tool page for one loaded snapshot.
 * @param props The loaded detail and the callbacks that report outcomes to the page.
 * @returns The white header (breadcrumb, title, chip, actions, tabs), the sectioned working copy with the Details card beside it, version history, comparison and where-used.
 * @remarks
 * Steps:
 * 1. Choose the working copy: the draft if any, else the latest version.
 * 2. Load the connector catalog for the connector choice; if it cannot be read, fall back to a text box so authoring is not blocked.
 * 3. Save validates (JSON objects, credential pair), then PUTs the draft; Publish needs a saved draft and a confirmation.
 * 4. A tool that writes or names a credential scope shows the maker-checker note: a different person must publish it.
 */
function ToolFormBody({
  detail,
  notices,
  onChanged,
  onFailure,
}: {
  detail: ToolDetail;
  notices: ReactNode;
  onChanged(message: string): void;
  onFailure(f: CatalogFailure): void;
}) {
  const [params] = useSearchParams();
  const [tab, setTab] = useState("basics");
  const [usageCount, setUsageCount] = useState<number | null>(null);
  const onUsageCount = useCallback((count: number) => setUsageCount(count), []);
  const {
    toolCatalogClient,
    connectorCatalogClient,
    connectorOperationsClient,
  } = useClients();
  const access = useAgentHubAccess();
  const requireSecondPerson = useRequireSecondPerson();
  const { tool } = detail;
  const versions = useMemo(
    () =>
      [...detail.versions].sort((a, b) => b.versionNumber - a.versionNumber),
    [detail.versions],
  );
  const draft = versions.find((v) => v.status === "Draft");
  const latestPublished = versions.find((v) => v.status === "Published");
  const working = draft ?? versions[0];
  const initial = useMemo(() => formFrom(working), [working]);
  const [form, setForm] = useState<ToolForm>(initial);
  const [action, setAction] = useState<"save" | "publish" | null>(null);
  const busy = action !== null;
  const [waitingForOther, setWaitingForOther] = useState(false);
  const [confirmPublish, setConfirmPublish] = useState(false);
  const [showProblems, setShowProblems] = useState(false);
  const connectors = useHubLoad(
    () => connectorCatalogClient.listConnectors(),
    [connectorCatalogClient],
  );

  const connectorForOps = form.connectorType.trim();
  const operations = useHubLoad(
    () =>
      connectorForOps === ""
        ? Promise.resolve<ConnectorOperation[]>([])
        : connectorOperationsClient.listOperations(connectorForOps),
    [connectorOperationsClient, connectorForOps],
  );
  const operationList =
    operations.state.status === "ready"
      ? pickableOperations(operations.state.data)
      : [];
  const selectedOperationKey =
    form.connectorOperationKey || defaultOperationKey(form.connectorType);
  const selectedOperation = operationList.find(
    (o) => o.operationKey === selectedOperationKey,
  );
  const configHint = selectedOperation
    ? configHintOf(selectedOperation.inputSchemaJson)
    : null;

  const readOnly = !access.canEditTool || tool.isArchived;
  const dirty = JSON.stringify(form) !== JSON.stringify(initial);
  const problems = validateForm(form, selectedOperation);
  // The side effect is never typed: it comes from the chosen (or default) operation. Without a catalog entry the stored value is kept.
  const defMode = form.mode === "definition";
  const browserMode = defMode && form.pin.engine === BROWSER_ENGINE;
  const effectiveSideEffect: ToolSideEffect = defMode
    ? "ReadOnly"
    : selectedOperation
      ? selectedOperation.sideEffect === "Write"
        ? "Write"
        : "ReadOnly"
      : form.sideEffect;
  const needsChecker =
    effectiveSideEffect === "Write" ||
    (defMode
      ? form.pin.credentialScopeName !== "" || !!form.pin.secureField
      : form.credentialScopeName.trim() !== "");
  const connectorOptions =
    connectors.state.status === "ready" ? connectors.state.data : null;

  /** Saves the draft; reports success or the failure to the page. */
  async function save() {
    setShowProblems(true);
    if (problems.length > 0) return;
    setAction("save");
    try {
      await toolCatalogClient.saveToolDraft(
        tool.toolId,
        toDraft({ ...form, sideEffect: effectiveSideEffect }),
      );
      onChanged("Draft saved.");
    } catch (e) {
      onFailure(describeCatalogFailure(e, "save this draft"));
    } finally {
      setAction(null);
    }
  }

  /** Publishes the draft with the row version this page loaded. */
  async function publish() {
    if (!draft) return;
    setConfirmPublish(false);
    setAction("publish");
    setWaitingForOther(false);
    try {
      await toolCatalogClient.publishToolVersion(
        draft.toolVersionId,
        draft.rowVersion,
      );
      onChanged(
        `Version ${draft.versionNumber} is published and can no longer be changed. Your next change starts version ${draft.versionNumber + 1}.`,
      );
    } catch (e) {
      const failed = describeCatalogFailure(e, "publish this version");
      // The server said a different person must publish: the status line shows the draft waiting for that person.
      if (failed.kind === "maker-checker") setWaitingForOther(true);
      onFailure(failed);
    } finally {
      setAction(null);
    }
  }

  const set = <K extends keyof ToolForm>(key: K, value: ToolForm[K]) =>
    setForm((f) => ({ ...f, [key]: value }));

  /** Changes the connector; the operation chosen for the old one no longer applies, so it goes back to the new connector's default. */
  const chooseConnector = (type: string) =>
    setForm((f) => ({ ...f, connectorType: type, connectorOperationKey: "" }));

  /**
   * Chooses an operation and pre-fills what it implies.
   * @param key The operation key picked in the list.
   * @remarks Steps: find the Available operation (a Planned one is disabled in the list and ignored here); keep its key; replace the input schema with the operation's own, minus the platform-only `x-operationConfigSchema` keyword; set the side effect from the operation (Write or Read only). Credentials are never filled in: the hint is only shown.
   */
  const chooseOperation = (key: string) => {
    const op = operationList.find((o) => o.operationKey === key);
    if (!op || op.status !== "Available") return;
    setForm((f) => ({
      ...f,
      connectorOperationKey: op.operationKey,
      inputSchemaJson: prefillInputSchema(op.inputSchemaJson),
      sideEffect: op.sideEffect === "Write" ? "Write" : "ReadOnly",
    }));
  };

  const chip = versionChip({
    published: latestPublished?.versionNumber ?? null,
    draft: draft?.versionNumber ?? null,
    dirty,
    archived: tool.isArchived,
    canEdit: !readOnly,
    canPublish: access.canPublishTool,
    waitingForOther,
  });
  const canPublishNow = access.canPublishTool && !tool.isArchived;
  const nextVersion = draft
    ? draft.versionNumber
    : (versions[0]?.versionNumber ?? 0) + 1;
  const projectLabel =
    tool.projectName ??
    (tool.projectId ? "a project you are not in" : "Tenant-wide");
  const subtitle = [
    tool.description,
    defMode
      ? "Connection from a definition"
      : form.connectorType.trim() || null,
    `Project ${projectLabel}`,
  ]
    .filter(Boolean)
    .join(" · ");
  const tabs: TabDef[] = [
    { id: "basics", label: "Basics" },
    ...(!browserMode ? [{ id: "input", label: "Input" }] : []),
    ...(!defMode ? [{ id: "settings", label: "Settings" }] : []),
    ...(!browserMode ? [{ id: "advanced", label: "Advanced" }] : []),
  ];
  /** Shows a panel only when its tab is selected; hidden panels stay in the page so nothing typed is lost. */
  const panel = (id: string, label: string, body: ReactNode) => (
    <div
      key={id}
      role="tabpanel"
      aria-label={`${label} section`}
      hidden={tab !== id}
      className={tab === id ? "flex flex-col gap-4" : "hidden"}
    >
      {body}
    </div>
  );

  /** The one quiet line under the header: what saving does, or why the page is read-only (the safety wording is unchanged). */
  let infoText: string;
  if (tool.isArchived)
    infoText =
      "This tool is archived. It cannot be added to an agent, and an agent version that pins it is refused until it is unarchived.";
  else if (!access.canEditTool)
    infoText =
      "You can view this tool, but changing it needs permission to manage tools.";
  else
    infoText = `Changes are saved as version ${nextVersion}. ${access.canPublishTool ? "Publishing needs a second person when the tool writes data or uses a credential." : "Someone with permission to publish makes it live."}`;

  /** Opens the collapsed version history and scrolls to it (the Details card's link). */
  function openHistory() {
    const section = document.getElementById("tool-version-history");
    const details = section?.querySelector("details");
    if (details) details.open = true;
    section?.scrollIntoView?.({ behavior: "smooth", block: "start" });
  }

  /** Whether any header action applies to this caller and state (the group is left out when none does). */
  const hasActions = !readOnly || canPublishNow || access.canArchiveTool;
  const actions = (
    <>
      <ToolArchiveControls
        tool={tool}
        appearance="header"
        onChanged={() =>
          onChanged(tool.isArchived ? "Tool restored." : "Tool archived.")
        }
      />
      {!readOnly && (
        <GuardedButton
          variant="secondary"
          reasonDisplay="hidden"
          busy={action === "save"}
          busyLabel="Saving..."
          disabled={busy}
          disabledReason={saveBlockedReason(dirty)}
          onClick={() => void save()}
        >
          Save draft
        </GuardedButton>
      )}
      {canPublishNow && (
        <GuardedButton
          variant="primary"
          reasonDisplay="hidden"
          aria-label={
            draft ? `Publish version ${draft.versionNumber}` : undefined
          }
          busy={action === "publish"}
          busyLabel="Publishing..."
          disabled={busy}
          disabledReason={publishBlockedReason(draft !== undefined, dirty)}
          onClick={() => setConfirmPublish(true)}
        >
          Publish
        </GuardedButton>
      )}
    </>
  );

  const detailsCard = (
    <DetailsCard
      facts={[
        {
          label: "Tool ID",
          value: tool.toolId,
          mono: true,
          note: "never changes",
        },
        {
          label: "Project",
          value: (
            <ProjectCell name={tool.projectName} projectId={tool.projectId} />
          ),
        },
        ...(latestPublished
          ? [
              {
                label: "Published version",
                value: `v${latestPublished.versionNumber}${latestPublished.publishedAt ? ` · ${new Date(latestPublished.publishedAt).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" })}` : ""}`,
              },
            ]
          : []),
        ...(usageCount !== null
          ? [
              {
                label: "Used by",
                value: `${usageCount} ${usageCount === 1 ? "agent" : "agents"}`,
              },
            ]
          : []),
      ]}
      footer={
        <button
          type="button"
          onClick={openHistory}
          className="cursor-pointer rounded-sm text-sm font-semibold text-accent-text hover:underline"
        >
          {`Version history (${versions.length})`}
        </button>
      }
    />
  );

  const refusals = versions
    .filter((v) => v.isDefinitionBacked && v.definitionRefusalCode)
    .map((v) => (
      <Alert
        key={v.toolVersionId}
        tone="warning"
        title={`Version ${v.versionNumber} cannot run`}
      >
        {definitionRefusalMessage(v.definitionRefusalCode)}
      </Alert>
    ));

  return (
    <DetailPageLayout
      crumbs={toolCrumbs(params)}
      current={tool.name}
      title={tool.name}
      chip={chip}
      subtitle={subtitle}
      subtitleTitle={subtitle}
      actions={hasActions ? actions : undefined}
      actionsLabel="Tool actions"
      tabs={{ label: "Tool sections", tabs, value: tab, onChange: setTab }}
      notices={
        <>
          {notices}
          {refusals}
        </>
      }
      infoLine={infoText}
      infoTestId="tool-info-line"
      aboveBody={
        <>
          {needsChecker && (
            <p className="text-sm text-ink-soft" data-testid="tool-checker-note">
              {requireSecondPerson === false
                ? "This tool writes or uses a credential scope. A second person is not required in this tenant, so you can publish it yourself; it is recorded as self-approved."
                : "This tool writes or uses a credential scope, so a different person must publish it."}
            </p>
          )}
          {latestPublished &&
            isSelfApproved(latestPublished.authoredBy, latestPublished.publishedBy) &&
            requireSecondPerson === false && (
              <p className="text-sm font-medium text-ink" data-testid="tool-approved-by-you">
                {SELF_APPROVED_TEXT}
              </p>
            )}
          {showProblems && problems.length > 0 && (
            <Alert tone="warning" title="Fix these first">
              <ul className="list-disc pl-5">
                {problems.map((p) => (
                  <li key={p}>{p}</li>
                ))}
              </ul>
            </Alert>
          )}
        </>
      }
      details={detailsCard}
      overlays={
        confirmPublish && draft ? (
          <ConfirmDialog
            title="Publish version"
            confirmLabel={`Publish version ${draft.versionNumber}`}
            busy={busy}
            onConfirm={() => void publish()}
            onCancel={() => setConfirmPublish(false)}
          >
            Publish version {draft.versionNumber} of{" "}
            <strong className="text-ink">{tool.name}</strong>? A published
            version can never be changed, and its name and description are
            frozen with it.
            {draft.sideEffect === "Write" && (
              <span className="mt-2 block" data-testid="publish-changes-data">
                This tool can change data in the target system, so a second
                person must publish it.
              </span>
            )}
          </ConfirmDialog>
        ) : null
      }
    >
      <section aria-label="Working copy" className="flex flex-col gap-4">
        {panel(
          "basics",
          "Basics",
          <Section
            title="What the tool does"
            description="Where the tool gets its data, and the one thing it does."
          >
            {(!readOnly || defMode) && (
              <fieldset className="flex flex-wrap gap-4" disabled={readOnly}>
                <legend className="field-label">Connector source</legend>
                <label className="flex items-center gap-2 text-sm">
                  <input
                    type="radio"
                    name="tool-mode"
                    checked={!defMode}
                    onChange={() => setForm((f) => ({ ...f, mode: "builtin" }))}
                  />
                  Built-in connector
                </label>
                <label className="flex items-center gap-2 text-sm">
                  <input
                    type="radio"
                    name="tool-mode"
                    checked={defMode}
                    onChange={() =>
                      setForm((f) => ({ ...f, mode: "definition" }))
                    }
                  />
                  Connection from a definition
                </label>
              </fieldset>
            )}

            {defMode ? (
              <DefinitionToolSection
                values={form.pin}
                readOnly={readOnly}
                projectId={tool.projectId}
                onChange={(patch) =>
                  setForm((f) => ({ ...f, pin: { ...f.pin, ...patch } }))
                }
              />
            ) : (
              <>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <div>
                    <label className="field-label" htmlFor="tool-connector">
                      Connector
                    </label>
                    {connectors.state.status === "loading" ? (
                      <select
                        id="tool-connector"
                        className="field-input"
                        disabled
                        value=""
                      >
                        <option value="">Loading connectors…</option>
                      </select>
                    ) : connectorOptions && connectorOptions.length > 0 ? (
                      <select
                        id="tool-connector"
                        className="field-input"
                        value={form.connectorType}
                        disabled={readOnly}
                        onChange={(e) => chooseConnector(e.target.value)}
                      >
                        <option value="">Choose a connector</option>
                        {form.connectorType !== "" &&
                          !connectorOptions.some(
                            (c) => c.connectorType === form.connectorType,
                          ) && (
                            <option
                              value={form.connectorType}
                            >{`${form.connectorType} (not in the catalog)`}</option>
                          )}
                        {connectorOptions.map((c) => (
                          <option
                            key={c.connectorType}
                            value={c.connectorType}
                          >{`${c.displayName} (${c.connectorType})`}</option>
                        ))}
                      </select>
                    ) : (
                      <input
                        id="tool-connector"
                        className="field-input"
                        value={form.connectorType}
                        disabled={readOnly}
                        onChange={(e) => chooseConnector(e.target.value)}
                      />
                    )}
                    {connectors.state.status === "error" && (
                      <p className="field-hint">
                        The connector list could not be read, so the type is
                        typed by hand.
                      </p>
                    )}
                    {connectorOptions && connectorOptions.length === 0 && (
                      <p className="field-hint">
                        No connectors are registered, so the type is typed by
                        hand.
                      </p>
                    )}
                  </div>
                </div>

                {form.connectorType.trim() !== "" && (
                  <div>
                    <label className="field-label" htmlFor="tool-operation">
                      Operation
                    </label>
                    {operations.state.status === "loading" ? (
                      <select
                        id="tool-operation"
                        className="field-input"
                        disabled
                        value=""
                      >
                        <option value="">Loading operations…</option>
                      </select>
                    ) : operationList.length > 0 ? (
                      <select
                        id="tool-operation"
                        className="field-input"
                        value={selectedOperationKey}
                        disabled={readOnly}
                        onChange={(e) => chooseOperation(e.target.value)}
                      >
                        <option value="" disabled>
                          Choose an operation
                        </option>
                        {selectedOperationKey !== "" && !selectedOperation && (
                          <option
                            value={selectedOperationKey}
                          >{`${selectedOperationKey} (not in the catalog)`}</option>
                        )}
                        {operationList.map((o) => (
                          <option
                            key={o.operationKey}
                            value={o.operationKey}
                            disabled={o.status === "Planned"}
                          >
                            {o.status === "Planned"
                              ? `${o.displayName} (${o.operationKey}) - Planned: cannot run yet`
                              : `${o.displayName} (${o.operationKey})`}
                          </option>
                        ))}
                      </select>
                    ) : null}
                    {operations.state.status === "error" && (
                      <p className="field-hint">
                        The operation list could not be read, so the
                        connector&apos;s default operation is used.
                      </p>
                    )}
                    {operations.state.status === "ready" &&
                      operationList.length === 0 && (
                        <p className="field-hint">
                          This connector has no operations in the catalog.
                        </p>
                      )}
                    {operationList.some((o) => o.status === "Planned") && (
                      <p className="field-hint">
                        Planned operations are listed for reference and cannot
                        be chosen: the platform cannot run them yet, and a tool
                        that names one is refused.
                      </p>
                    )}
                    {selectedOperation && (
                      <div
                        className="mt-2 flex flex-col gap-1 rounded-md border border-line bg-surface-2 p-2"
                        data-testid="operation-summary"
                      >
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="text-sm font-medium text-ink">
                            {selectedOperation.displayName}
                          </span>
                          <OperationStatusBadge
                            status={selectedOperation.status}
                          />
                          <OperationRiskBadge risk={selectedOperation.risk} />
                          <ChangesDataBadge
                            sideEffect={selectedOperation.sideEffect}
                          />
                        </div>
                        <p className="text-xs text-ink-soft">
                          {selectedOperation.description}
                        </p>
                        {selectedOperation.credentialScopeHint && (
                          <p className="text-xs text-ink-soft">
                            Credential scope hint:{" "}
                            <span className="font-mono">
                              {selectedOperation.credentialScopeHint}
                            </span>
                            . Name the scope below; the secret itself is never
                            entered here.
                          </p>
                        )}
                        {!readOnly &&
                          selectedOperation.status === "Available" && (
                            <div>
                              <Button
                                size="sm"
                                variant="secondary"
                                onClick={() =>
                                  chooseOperation(
                                    selectedOperation.operationKey,
                                  )
                                }
                              >
                                Fill schema from this operation
                              </Button>
                            </div>
                          )}
                      </div>
                    )}
                  </div>
                )}
              </>
            )}
          </Section>,
        )}

        {!browserMode &&
          panel(
            "input",
            "Input",
            <Section
              title="What the model can send"
              description="The named fields the model may fill in when it calls this tool."
            >
              <SchemaEditor
                idPrefix="tool-input-schema"
                label="Input fields"
                value={form.inputSchemaJson}
                disabled={readOnly}
                jsonToggle={false}
                onChange={(text) => set("inputSchemaJson", text)}
              />
            </Section>,
          )}

        {!defMode &&
          panel(
            "settings",
            "Settings",
            <>
              <Section
                title="Settings"
                description="Connector-specific settings for the chosen operation. Never put a secret here: the server refuses content that looks like one."
              >
                <div>
                  <label className="field-label" htmlFor="tool-config">
                    Operation settings (JSON)
                  </label>
                  <textarea
                    id="tool-config"
                    className="field-input font-mono"
                    rows={4}
                    value={form.operationConfigJson}
                    disabled={readOnly}
                    onChange={(e) => set("operationConfigJson", e.target.value)}
                  />
                  {!isJsonObject(form.operationConfigJson) && (
                    <p className="mt-1 text-xs text-danger">
                      This is not valid JSON for an object.
                    </p>
                  )}
                  {configHint && (
                    <div
                      className="mt-2 flex flex-col gap-1 rounded-md border border-line bg-surface-2 p-2 text-xs text-ink-soft"
                      data-testid="config-hint"
                    >
                      <p>{`This operation expects these settings${configHint.required.length > 0 ? ` (required: ${configHint.required.join(", ")})` : ""}:`}</p>
                      <ul className="list-disc pl-5">
                        {configHint.fields.map((f) => (
                          <li key={f.name}>
                            <span className="font-mono">{f.name}</span>
                            {f.description ? `: ${f.description}` : ""}
                          </li>
                        ))}
                      </ul>
                      {!readOnly &&
                        form.operationConfigJson.trim() === "{}" &&
                        configHint.required.length > 0 && (
                          <div>
                            <Button
                              size="sm"
                              variant="secondary"
                              onClick={() =>
                                set("operationConfigJson", configHint.template)
                              }
                            >
                              Insert settings template
                            </Button>
                          </div>
                        )}
                    </div>
                  )}
                </div>
              </Section>

              <Section
                title="Credential"
                description="Only the name of a credential held by the Credential Broker. The secret itself is never shown or entered here. Leave both empty if the tool needs none."
              >
                <fieldset className="flex flex-col gap-2" disabled={readOnly}>
                  <legend className="field-label">
                    Credential (by name only)
                  </legend>
                  <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                    <div>
                      <label className="field-label" htmlFor="tool-cred-target">
                        Credential target type
                      </label>
                      <input
                        id="tool-cred-target"
                        className="field-input"
                        value={form.credentialTargetType}
                        onChange={(e) =>
                          set("credentialTargetType", e.target.value)
                        }
                      />
                    </div>
                    <div>
                      <label className="field-label" htmlFor="tool-cred-scope">
                        Credential scope name
                      </label>
                      <input
                        id="tool-cred-scope"
                        className="field-input"
                        value={form.credentialScopeName}
                        onChange={(e) =>
                          set("credentialScopeName", e.target.value)
                        }
                      />
                    </div>
                  </div>
                </fieldset>
              </Section>
            </>,
          )}

        {!browserMode &&
          panel(
            "advanced",
            "Advanced",
            <Section
              title="Advanced"
              description="The input fields as JSON text."
            >
              <div>
                <label className="field-label" htmlFor="tool-schema">
                  Input schema (JSON)
                </label>
                <textarea
                  id="tool-schema"
                  className="field-input font-mono"
                  rows={8}
                  value={form.inputSchemaJson}
                  disabled={readOnly}
                  onChange={(e) => set("inputSchemaJson", e.target.value)}
                />
                {!isJsonObject(form.inputSchemaJson) && (
                  <p className="mt-1 text-xs text-danger">
                    This is not valid JSON for an object.
                  </p>
                )}
                <p className="field-hint">
                  The same schema as the fields above, as JSON. A JSON Schema
                  describing the arguments the model may supply.
                </p>
              </div>
            </Section>,
          )}
      </section>

      <CollapsibleSection
        id="tool-version-history"
        title="Version history"
        label="Version history"
        summary={
          versions.length === 0
            ? "No versions yet"
            : `${versions.length} ${versions.length === 1 ? "version" : "versions"}`
        }
      >
        {versions.length === 0 ? (
          <p className="text-sm text-ink-soft">
            No versions yet. Save a draft to create version 1.
          </p>
        ) : (
          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <table className="data-table">
              <caption className="sr-only">Versions of this tool</caption>
              <thead>
                <tr>
                  <th scope="col">Version</th>
                  <th scope="col">Status</th>
                  <th scope="col">Connector</th>
                  <th scope="col">Operation</th>
                  <th scope="col">Credential scope</th>
                  <th scope="col">Created</th>
                  <th scope="col">Published</th>
                </tr>
              </thead>
              <tbody>
                {versions.map((v) => (
                  <tr key={v.toolVersionId}>
                    <td className="tabular-nums">{`v${v.versionNumber}`}</td>
                    <td>
                      <StatusPill
                        status={
                          v.status === "Published" ? "Published" : "Draft"
                        }
                      />
                    </td>
                    <td>{v.connectorType}</td>
                    <td className="font-mono">
                      {v.isDefinitionBacked
                        ? (v.definitionOperationKey ?? (
                            <span className="text-ink-muted">None</span>
                          ))
                        : (v.effectiveOperationKey ??
                          v.connectorOperationKey ?? (
                            <span className="text-ink-muted">None</span>
                          ))}
                      {v.isDefinitionBacked && (
                        <span className="ml-1 font-sans text-xs text-ink-muted">
                          (connection)
                        </span>
                      )}
                      {v.operationStatus === "Planned" && (
                        <span className="ml-1 font-sans text-xs text-ink-muted">
                          (Planned)
                        </span>
                      )}
                      {v.sideEffect === "Write" && (
                        <span className="ml-2 font-sans">
                          <ChangesDataBadge sideEffect={v.sideEffect} />
                        </span>
                      )}
                    </td>
                    <td>
                      {v.credentialScopeName ? (
                        `${v.credentialTargetType ?? ""}/${v.credentialScopeName}`
                      ) : (
                        <span className="text-ink-muted">None</span>
                      )}
                    </td>
                    <td>{new Date(v.createdAt).toLocaleString()}</td>
                    <td>
                      {v.publishedAt
                        ? new Date(v.publishedAt).toLocaleString()
                        : "—"}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {versions
          .filter(
            (v) =>
              v.isDefinitionBacked &&
              fixedRowsFromJson(v.fixedParametersJson).length > 0,
          )
          .map((v) => (
            <p
              key={`fixed-${v.toolVersionId}`}
              className="text-sm text-ink-soft"
              data-testid="fixed-parameters-readonly"
            >
              {`Version ${v.versionNumber} fixes these parameters (not offered to the model, read-only): `}
              {fixedRowsFromJson(v.fixedParametersJson)
                .map((r) => `${r.name} = ${r.value}`)
                .join(", ")}
            </p>
          ))}
        {versions
          .filter((v) => secureTextRefFromJson(v.fixedParametersJson))
          .map((v) => {
            const ref = secureTextRefFromJson(v.fixedParametersJson);
            return (
              <p
                key={`secure-${v.toolVersionId}`}
                className="text-sm text-ink-soft"
                data-testid="secure-text-readonly"
              >
                {ref?.legacyScope
                  ? `Version ${v.versionNumber} types secure text: the ${ref.field} from credential scope ${ref.legacyScope} (saved before Credential assets; choose an asset to replace it). The value is never shown, and the model cannot change it.`
                  : `Version ${v.versionNumber} types secure text: the ${ref?.field} from Credential asset ${ref?.credentialAsset}. The value is never shown, and the model cannot change it.`}
              </p>
            );
          })}

        <section aria-label="Compare versions" className="flex flex-col gap-3">
          <h4 className="font-display text-base font-semibold text-ink">
            Compare versions
          </h4>
          <VersionCompare
            versions={versions.map((v) => ({
              id: v.toolVersionId,
              versionNumber: v.versionNumber,
              status: v.status,
            }))}
          >
            {(fromId, toId) => {
              const from = versions.find((v) => v.toolVersionId === fromId);
              const to = versions.find((v) => v.toolVersionId === toId);
              if (!from || !to) return null;
              return (
                <div className="flex flex-col gap-3">
                  <h5 className="text-sm font-medium text-ink">Input schema</h5>
                  <DiffText
                    label={`Input schema, version ${from.versionNumber} to version ${to.versionNumber}`}
                    lines={diffLines(from.inputSchemaJson, to.inputSchemaJson)}
                  />
                  <h5 className="text-sm font-medium text-ink">Other fields</h5>
                  <FieldChangeList changes={toolFieldChanges(from, to)} />
                </div>
              );
            }}
          </VersionCompare>
        </section>
      </CollapsibleSection>

      <CollapsibleSection title="Where this tool is used" label="Where used">
        <ToolUsagePanel toolId={tool.toolId} onCount={onUsageCount} />
      </CollapsibleSection>
    </DetailPageLayout>
  );
}
