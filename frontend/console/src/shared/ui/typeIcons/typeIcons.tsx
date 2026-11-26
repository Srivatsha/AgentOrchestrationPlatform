/**
 * File: typeIcons.tsx
 * Added 2026-11-19 (build-connection-wizard, deliverable 6). The ONE registry that maps a connection type's icon key
 * (declared by the server on each type card: sql-server, postgresql, oracle, mongodb, amazon-s3, azure-blob,
 * upload-file, rest-api, mcp, and for the Mailbox type mail and mailbox, and browser for the Browser type) to a local SVG. Replacing a logo is one change in this file. Every icon is drawn here as
 * inline SVG: nothing is loaded from the internet, no icon library is used, and no SVG source mentions a URL (a test
 * proves it).
 *
 * Brand decision (owner asked for each product's mark where its guidelines allow it): this Console cannot browse a
 * vendor's brand centre, and the vendors' own rules decide. From knowledge of those rules: Microsoft (SQL Server, Azure)
 * and Oracle marks are not licensed for use in third-party product screens without permission; MongoDB's leaf and
 * PostgreSQL's elephant are trademarks used under a written policy; Amazon's S3 mark may appear in architecture diagrams
 * but its guidelines forbid implying endorsement in a product UI. Use is therefore not clearly permitted for any of
 * them, so every type shows a NEUTRAL, hand-drawn glyph (cylinder, bucket, node, plug, file) plus the product name as
 * text. If the owner later obtains permission for a vendor mark, replace that one entry; nothing else changes.
 *
 * Icons are decorative: `aria-hidden`, never the only carrier of the name, stroke `currentColor` so they follow both
 * themes.
 */
import type { ComponentType, SVGProps } from 'react';

/** Props every type icon accepts. */
export interface TypeIconGlyphProps extends SVGProps<SVGSVGElement> {
  size?: number;
}

/** The shared SVG attributes: a square size on a 24-unit grid, stroke only, decorative. */
function base({ size = 22, ...rest }: TypeIconGlyphProps) {
  return {
    width: size,
    height: size,
    viewBox: '0 0 24 24',
    fill: 'none',
    stroke: 'currentColor',
    strokeWidth: 1.6,
    strokeLinecap: 'round' as const,
    strokeLinejoin: 'round' as const,
    'aria-hidden': true as const,
    focusable: false as const,
    ...rest,
  };
}

/** A database cylinder shared by the four database glyphs. */
function Cylinder() {
  return (
    <>
      <ellipse cx="12" cy="5.5" rx="7" ry="2.5" />
      <path d="M5 5.5v13c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5v-13" />
    </>
  );
}

/** SQL Server: a cylinder with table rows (neutral). */
export function SqlServerGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <Cylinder />
      <path d="M5 11c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5" />
      <path d="M5 15.5c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5" />
    </svg>
  );
}

/** PostgreSQL: a cylinder with a small table grid (neutral). */
export function PostgresGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <Cylinder />
      <path d="M9 12.5h6M9 16h6M12 11v7" />
    </svg>
  );
}

/** Oracle: a cylinder with a ring (neutral). */
export function OracleGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <Cylinder />
      <circle cx="12" cy="14.5" r="2.2" />
    </svg>
  );
}

/** MongoDB: stacked documents, a collection (neutral). */
export function MongoGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <rect x="4" y="3" width="12" height="15" rx="1.5" />
      <path d="M8 21h10a2 2 0 0 0 2-2V8" />
      <path d="M7.5 8h5M7.5 11.5h5M7.5 15h3" />
    </svg>
  );
}

/** Amazon S3: a storage bucket (neutral). */
export function BucketGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <ellipse cx="12" cy="6" rx="8" ry="2.5" />
      <path d="M4 6l2.2 12.4c.2 1.2 2.7 2.1 5.8 2.1s5.6-.9 5.8-2.1L20 6" />
    </svg>
  );
}

/** Azure Blob: a storage cube (neutral). */
export function BlobGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <path d="M12 3l8 4.5v9L12 21l-8-4.5v-9L12 3Z" />
      <path d="M4 7.5l8 4.5 8-4.5M12 12v9" />
    </svg>
  );
}

/** Upload file: a file with an upward arrow. */
export function UploadFileGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8l-5-5Z" />
      <path d="M14 3v5h5" />
      <path d="M12 17v-6M9.5 13.5 12 11l2.5 2.5" />
    </svg>
  );
}

/** REST API: a plug. */
export function PlugGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <path d="M9 3v5M15 3v5" />
      <path d="M6 8h12v3a6 6 0 0 1-12 0V8Z" />
      <path d="M12 17v4" />
    </svg>
  );
}

/** MCP server: connected nodes. */
export function NodesGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="6" r="2.5" />
      <circle cx="5.5" cy="18" r="2.5" />
      <circle cx="18.5" cy="18" r="2.5" />
      <path d="M10.7 8.2 6.8 15.8M13.3 8.2l3.9 7.6M8 18h8" />
    </svg>
  );
}

/** Mail (email intake): a plain envelope with its flap, neutral and local. */
export function MailGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <rect x="3" y="5" width="18" height="14" rx="2" />
      <path d="M3.5 7l8.5 6 8.5-6" />
    </svg>
  );
}

/** The server's key for the Mailbox type is `mailbox`: the same envelope, a separate component so the registry keeps one glyph per key. */
export function MailboxGlyph(props: TypeIconGlyphProps) {
  return <MailGlyph {...props} />;
}

/** Browser (website): a neutral globe inside a window frame, drawn locally. */
export function BrowserGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <rect x="3" y="4" width="18" height="16" rx="2" />
      <path d="M3 8.5h18" />
      <circle cx="12" cy="14.5" r="3.6" />
      <path d="M8.4 14.5h7.2M12 10.9c-1.4 1.6-1.4 5.6 0 7.2M12 10.9c1.4 1.6 1.4 5.6 0 7.2" />
    </svg>
  );
}

/** The fallback for an unknown key: a plain connector node. */
export function GenericConnectionGlyph(props: TypeIconGlyphProps) {
  return (
    <svg {...base(props)}>
      <circle cx="12" cy="12" r="3" />
      <path d="M12 3v6M12 15v6M3 12h6M15 12h6" />
    </svg>
  );
}

/** The registry: icon key to glyph. The server declares the keys on its type cards. */
export const TYPE_ICONS: Readonly<Record<string, ComponentType<TypeIconGlyphProps>>> = {
  'sql-server': SqlServerGlyph,
  postgresql: PostgresGlyph,
  oracle: OracleGlyph,
  mongodb: MongoGlyph,
  'amazon-s3': BucketGlyph,
  'azure-blob': BlobGlyph,
  'upload-file': UploadFileGlyph,
  'rest-api': PlugGlyph,
  mcp: NodesGlyph,
  mail: MailGlyph,
  mailbox: MailboxGlyph,
  browser: BrowserGlyph,
};

/** Every key the registry knows, in the card order. */
export const TYPE_ICON_KEYS: readonly string[] = Object.keys(TYPE_ICONS);

/**
 * Draws a connection type's icon.
 * @param props The icon key from the server (an unknown key draws the generic glyph, never a URL or markup) and a size in pixels.
 * @returns A decorative SVG wrapped in a span carrying `data-type-icon` with the key actually drawn.
 * @remarks Steps: look the key up in the registry (own keys only); fall back to the generic glyph; the glyph itself is `aria-hidden`, so the product name must be shown as text next to it.
 */
export function TypeIcon({ iconKey, size = 22 }: { iconKey: string; size?: number }) {
  const known = Object.prototype.hasOwnProperty.call(TYPE_ICONS, iconKey);
  const Glyph = known ? TYPE_ICONS[iconKey] : GenericConnectionGlyph;
  return (
    <span data-type-icon={known ? iconKey : 'generic'} aria-hidden="true" className="inline-flex shrink-0 text-ink-soft">
      <Glyph size={size} />
    </span>
  );
}
