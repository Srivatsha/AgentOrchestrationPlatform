/**
 * File: icons.tsx
 * A small, hand-rolled line-icon set (no external dependency) used throughout the shell and
 * every module's nav/empty-state/status iconography. Stroke-based, 1.5px, currentColor -- so
 * every icon inherits whatever text color its context sets and adapts to both themes for free,
 * the same way `tokens.css`'s palette already does. Icons are decorative (aria-hidden) unless given an aria-label, aria-labelledby or role. Kept to exactly the set this app actually
 * uses; not a general-purpose icon library.
 */
import type { SVGProps } from 'react';

type IconProps = SVGProps<SVGSVGElement> & { size?: number };

/**
 * Builds the shared SVG attributes every icon spreads onto its `<svg>`: a square `size` (default 18)
 * on a 24-unit viewBox, no fill, and a 1.75 round-capped `currentColor` stroke so the icon takes its
 * text color from context in both themes. Any other prop (className, aria-*) overrides or passes through.
 * @param props The icon props: an optional `size` in pixels plus any SVG attribute.
 * @returns The attribute object to spread on `<svg>`.
 */
function base(props: IconProps) {
  const { size = 18, ...rest } = props;
  // Decorative unless the caller names the icon (aria-label, aria-labelledby or a role): then it is left visible to assistive tech.
  const named = rest['aria-label'] !== undefined || rest['aria-labelledby'] !== undefined || rest.role !== undefined;
  return {
    ...(named ? {} : { 'aria-hidden': true as const }),
    width: size,
    height: size,
    viewBox: '0 0 24 24',
    fill: 'none',
    stroke: 'currentColor',
    strokeWidth: 1.75,
    strokeLinecap: 'round' as const,
    strokeLinejoin: 'round' as const,
    ...rest,
  };
}

/** Dashboard: four tiles of mixed size, the overview/landing page. */
export function IconDashboard(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="3" y="3" width="7" height="9" rx="1.5" />
      <rect x="14" y="3" width="7" height="5" rx="1.5" />
      <rect x="14" y="12" width="7" height="9" rx="1.5" />
      <rect x="3" y="16" width="7" height="5" rx="1.5" />
    </svg>
  );
}

/** Runs: a play triangle in a circle, a workflow run being executed. */
export function IconRuns(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="12" r="9" />
      <path d="M10 8.5v7l6-3.5-6-3.5Z" />
    </svg>
  );
}

/** Release / environments: a box with an upward arrow (what is deployed). */
export function IconRelease(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M4 14v5a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-5" />
      <path d="M12 16V3" />
      <path d="m7.5 7.5 4.5-4.5 4.5 4.5" />
    </svg>
  );
}

/** Approvals: a clipboard with a tick, a human decision waiting on a person. */
export function IconApprovals(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="4" y="3" width="16" height="18" rx="2" />
      <path d="M8 11.5l2.5 2.5L16 8.5" />
    </svg>
  );
}

/** Projects: a folder, the container a workflow lives in. */
export function IconProjects(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M3 7a2 2 0 0 1 2-2h4l2 2.5h8a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7Z" />
    </svg>
  );
}

/** Queues: three stacked horizontal bars, work waiting in line. */
export function IconQueues(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="3" y="4" width="18" height="4.5" rx="1.25" />
      <rect x="3" y="10" width="18" height="4.5" rx="1.25" />
      <rect x="3" y="16" width="18" height="4.5" rx="1.25" />
    </svg>
  );
}

/** Assets: a database cylinder, stored data and files. */
export function IconAssets(props: IconProps) {
  return (
    <svg {...base(props)}>
      <ellipse cx="12" cy="6" rx="8" ry="3" />
      <path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6" />
      <path d="M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3" />
    </svg>
  );
}

/** Personas: two people, the identities agents act as. */
export function IconPersonas(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="9" cy="8" r="3.25" />
      <path d="M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6" />
      <circle cx="17.5" cy="7.5" r="2.5" />
      <path d="M15.8 14.3c2.6.3 4.7 2.6 4.7 5.7" />
    </svg>
  );
}

/** Users: one person, a single account in the tenant directory. */
export function IconUsers(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="8" r="3.5" />
      <path d="M5 20c0-3.9 3.1-7 7-7s7 3.1 7 7" />
    </svg>
  );
}

/** Chevron pointing down: an expanded disclosure or open menu. */
export function IconChevronDown(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M6 9l6 6 6-6" />
    </svg>
  );
}

/** Chevron pointing right: a collapsed disclosure or "go to". */
export function IconChevronRight(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M9 6l6 6-6 6" />
    </svg>
  );
}

/** Double chevron pointing left: collapse the side navigation. */
export function IconChevronsLeft(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M11 17l-5-5 5-5" />
      <path d="M18 17l-5-5 5-5" />
    </svg>
  );
}

/** Plus sign: create or add. */
export function IconPlus(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M12 5v14M5 12h14" />
    </svg>
  );
}

/** Trash can: delete. */
export function IconTrash(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M4 7h16M9 7V5a2 2 0 0 1 2-2h2a2 2 0 0 1 2 2v2m-9 0 1 13a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-13" />
    </svg>
  );
}

/** Archive box: move out of the active list without deleting. */
export function IconArchive(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="3" y="4" width="18" height="4" rx="1" />
      <path d="M5 8v10a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8" />
      <path d="M10 12h4" />
    </svg>
  );
}

/** Circled "i": more information about an item. */
export function IconInfo(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 11v5M12 8h.01" />
    </svg>
  );
}

/** Cross: close or dismiss. */
export function IconX(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M6 6l12 12M18 6 6 18" />
    </svg>
  );
}

/** Key: a secret or encryption key (the secret-health rotation badge). */
export function IconKey(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="8" cy="15" r="4" />
      <path d="M10.85 12.15 19 4" />
      <path d="M18 5l2 2" />
      <path d="M15 8l2 2" />
    </svg>
  );
}

/** Padlock: a locked or permission-restricted item. */
export function IconLock(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="5" y="11" width="14" height="9" rx="2" />
      <path d="M8 11V7a4 4 0 0 1 8 0v4" />
    </svg>
  );
}

/** Pulse line: activity or run history. */
export function IconActivity(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M3 12h4l2-7 4 14 2-7h6" />
    </svg>
  );
}

/** Clock face: time, a deadline or a schedule. */
export function IconClock(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 7v5l3.5 2" />
    </svg>
  );
}

/** Radiating dot: cost or usage meter. */
export function IconSparkCost(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M12 2v3M12 19v3M4.2 4.2l2.1 2.1M17.7 17.7l2.1 2.1M2 12h3M19 12h3M4.2 19.8l2.1-2.1M17.7 6.3l2.1-2.1" />
      <circle cx="12" cy="12" r="3.25" />
    </svg>
  );
}

/** Door with an outward arrow: sign out. */
export function IconSignOut(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4" />
      <path d="M16 17l5-5-5-5M21 12H9" />
    </svg>
  );
}

/** Inbox tray: tasks assigned to the signed-in person. */
export function IconInbox(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M3 12h4.5l1.5 3h6l1.5-3H21" />
      <path d="M5.5 5h13L21 12v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-6L5.5 5Z" />
    </svg>
  );
}

/** Studio: three linked nodes, the workflow graph editor. */
export function IconStudio(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="6" cy="12" r="2.25" />
      <circle cx="18" cy="6" r="2.25" />
      <circle cx="18" cy="18" r="2.25" />
      <path d="M8 11l8-3.5M8 13l8 3.5" />
    </svg>
  );
}

/** Two sparkles: AI-assisted or generated content. */
export function IconSparkles(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M11 3l1.3 3.8L16 8l-3.7 1.2L11 13l-1.3-3.8L6 8l3.7-1.2L11 3Z" />
      <path d="M18 14l.8 2.2L21 17l-2.2.8L18 20l-.8-2.2L15 17l2.2-.8L18 14Z" />
    </svg>
  );
}

/** Two overlapping sheets: copy to the clipboard. */
export function IconCopy(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="9" y="9" width="11" height="11" rx="1.5" />
      <path d="M5 15V5.5A1.5 1.5 0 0 1 6.5 4H15" />
    </svg>
  );
}

/** Tick mark: done, selected or succeeded. */
export function IconCheck(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M5 12.5l4.5 4.5L19 7" />
    </svg>
  );
}

/** Added 2026-11-01 (Edit Project/Edit Workflow UX gap) - a pencil, used by every "Edit" action
 * this app's Projects/Workflows management surfaces need. */
export function IconEdit(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M4 20l1-4.5L15.5 5 19 8.5 8.5 19 4 20Z" />
      <path d="M13 7l3.5 3.5" />
    </svg>
  );
}

/** Angle brackets: code or a raw JSON view. */
export function IconCode(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M9 7 4 12l5 5M15 7l5 5-5 5" />
    </svg>
  );
}

/** A chip with pins: AI models and their routing (Configure > Models). */
export function IconModels(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="6" y="6" width="12" height="12" rx="2" />
      <rect x="9.5" y="9.5" width="5" height="5" rx="0.5" />
      <path d="M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3" />
    </svg>
  );
}

/** A hub: a centre node joined to three satellites; the Agent Hub (Build > Agent Hub). */
export function IconAgentHub(props: IconProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="12" r="2.5" />
      <circle cx="5" cy="6" r="1.75" />
      <circle cx="19" cy="6" r="1.75" />
      <circle cx="12" cy="20" r="1.75" />
      <path d="M10.2 10.4 6.4 7.2M13.8 10.4l3.8-3.2M12 14.5v3.8" />
    </svg>
  );
}

/** Two rounded links joined: a connection to an outside service (Configure > Connections). */
export function IconConnections(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1" />
      <path d="M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1" />
    </svg>
  );
}

/** A box split by a horizontal line: show two panels stacked (the Studio dock's split toggle). */
export function IconSplit(props: IconProps) {
  return (
    <svg {...base(props)}>
      <rect x="4" y="4" width="16" height="16" rx="2" />
      <path d="M4 12h16" />
    </svg>
  );
}

/** A sliders glyph: a selected item's properties (the Studio dock's Properties tab). */
export function IconProperties(props: IconProps) {
  return (
    <svg {...base(props)}>
      <path d="M4 7h10M18 7h2M4 17h2M10 17h10" />
      <circle cx="16" cy="7" r="2" />
      <circle cx="8" cy="17" r="2" />
    </svg>
  );
}

/** Back arrow: a left-pointing arrow, used by the back links on editor pages. Decorative by default (aria-hidden); the link carries the accessible name. */
export function IconArrowLeft(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M19 12H5" />
      <path d="m11 6-6 6 6 6" />
    </svg>
  );
}

// Added 2026-11-24 (build-console-polish part 3, step 2): step-type, status and action glyphs for Workflow Studio and the list pages.
// Same grid, stroke and decorative-by-default rule as the set above.

/** Agent: a robot head with an antenna (the "Agent" step). */
export function IconAgent(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <rect x="5" y="8" width="14" height="11" rx="3" />
      <path d="M12 8V5M9.5 13h.01M14.5 13h.01M9.5 16.5h5" />
      <circle cx="12" cy="4" r="1" />
    </svg>
  );
}

/** Wrench: run a tool, no model. */
export function IconWrench(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M14.5 6.5a4 4 0 0 0 4.9 5L20 12l-8 8a2.1 2.1 0 0 1-3-3l8-8-.5-.5a4 4 0 0 0-2-3.5l2.5 2.5Z" />
    </svg>
  );
}

/** Approval: a person with a check mark (a human decides). */
export function IconApproval(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="9" cy="8" r="3.25" />
      <path d="M3.5 19c.4-3 2.6-5 5.5-5 1 0 1.900.2 2.600.6" />
      <path d="m14.5 17 2 2 4-4.500" />
    </svg>
  );
}

/** Decision: a diamond with two outgoing paths (branch on a value). */
export function IconDecision(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M12 3l6 6-6 6-6-6 6-6Z" />
      <path d="M12 15v6M9 21h6" />
    </svg>
  );
}

/** Table: a grid with a header row (a spreadsheet or CSV table). */
export function IconTable(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <rect x="3" y="4" width="18" height="16" rx="2" />
      <path d="M3 10h18M3 15h18M9 10v10" />
    </svg>
  );
}

/** Transform: two opposed arrows (reshape data). */
export function IconTransform(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M4 8h14M14 4l4 4-4 4" />
      <path d="M20 16H6M10 12l-4 4 4 4" />
    </svg>
  );
}

/** Start or end: a ringed dot (a run's begin and end point). */
export function IconTerminal(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="12" cy="12" r="8" />
      <circle cx="12" cy="12" r="2.5" />
    </svg>
  );
}

/** Globe: an HTTP call to a service. */
export function IconGlobe(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M3.5 12h17M12 3.500c2.500 2.600 3.500 5.500 3.500 8.500s-1 5.900-3.500 8.500c-2.500-2.600-3.500-5.500-3.500-8.500s1-5.900 3.500-8.500Z" />
    </svg>
  );
}

/** Send: a paper plane (notify a webhook). */
export function IconSend(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M21 3 10.500 13.500M21 3l-6.500 18-4-7.500L3 9.500 21 3Z" />
    </svg>
  );
}

/** Mail: an envelope (the Send email step). */
export function IconMail(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <rect x="3" y="5" width="18" height="14" rx="2" />
      <path d="m3.500 7 8.500 6 8.500-6" />
    </svg>
  );
}

/** Fork: one path splitting into two (parallel fork). */
export function IconFork(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="12" cy="5" r="2" />
      <circle cx="6" cy="19" r="2" />
      <circle cx="18" cy="19" r="2" />
      <path d="M12 7v3c0 1.500-6 2.500-6 7M12 10c0 1.500 6 2.500 6 7" />
    </svg>
  );
}

/** Join: two paths merging into one (parallel join). */
export function IconJoin(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="6" cy="5" r="2" />
      <circle cx="18" cy="5" r="2" />
      <circle cx="12" cy="19" r="2" />
      <path d="M6 7c0 4.500 6 5.500 6 10M18 7c0 4.500-6 5.500-6 10" />
    </svg>
  );
}

/** Loop: two arrows chasing each other (for each). */
export function IconLoop(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M17 3l3 3-3 3" />
      <path d="M4 11V9.500A3.500 3.500 0 0 1 7.500 6H20" />
      <path d="M7 21l-3-3 3-3" />
      <path d="M20 13v1.500a3.500 3.500 0 0 1-3.500 3.500H4" />
    </svg>
  );
}

/** Sub-workflow: a small box nested in a larger one (call another workflow). */
export function IconSubWorkflow(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <rect x="3.500" y="4" width="17" height="16" rx="2.500" />
      <rect x="8" y="9" width="8" height="6" rx="1.500" />
    </svg>
  );
}

/** Chat bubble: one model turn in a harness conversation. */
export function IconChat(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M4 5.500A2.500 2.500 0 0 1 6.500 3h11A2.500 2.500 0 0 1 20 5.500v8a2.500 2.500 0 0 1-2.500 2.500H11l-4.500 4v-4h0A2.500 2.500 0 0 1 4 13.500v-8Z" />
    </svg>
  );
}

/** Neutral step glyph: a plain rounded square, the fallback for a step type with no icon of its own. */
export function IconStep(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <rect x="4.500" y="4.500" width="15" height="15" rx="3.500" />
    </svg>
  );
}

/** Play: a right-pointing triangle (start a run). */
export function IconPlay(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M7 4.500v15l12-7.500-12-7.500Z" />
    </svg>
  );
}

/** Save: a floppy outline. */
export function IconSave(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M5 4h11l3 3v12a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V4Z" />
      <path d="M8 4v5h7V4M8 20v-6h8v6" />
    </svg>
  );
}

/** Check in a circle: completed or passed. */
export function IconCheckCircle(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="12" cy="12" r="8.500" />
      <path d="m8.500 12.200 2.500 2.500 4.500-5" />
    </svg>
  );
}

/** Upload arrow: promote or publish a version. */
export function IconUpload(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <path d="M12 16V4M7 9l5-5 5 5" />
      <path d="M5 20h14" />
    </svg>
  );
}

/** Search: a magnifying glass. */
export function IconSearch(props: IconProps) {
  return (
    <svg aria-hidden="true" {...base(props)}>
      <circle cx="11" cy="11" r="6" />
      <path d="m20 20-4.500-4.500" />
    </svg>
  );
}
