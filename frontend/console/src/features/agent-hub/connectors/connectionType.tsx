/**
 * File: connectionType.tsx
 * Added 2026-11-19 (build-connection-wizard). Which connection TYPE (and icon) a connection shows in the list and on its
 * detail page. A connection summary carries no type key, so the type is derived from its definition's engine and
 * provider: the HTTP engine is "REST API", the relational engine with a SQL Server provider is "SQL Server", and anything
 * else shows the engine and provider names with the generic icon. The name is always shown as text beside the icon.
 * Updated 2026-11-19 (revision 1): the connections LIST now gets `typeKey` from the server's summary, so `typeFromKey` names
 * it (an unknown key shows the generic icon and the key text); `deriveType` stays for the detail page, which reads the definition.
 */
import { TypeIcon } from '@/shared/ui/typeIcons/typeIcons';

/** A type's key, display name and icon key. */
export interface DerivedType {
  typeKey: string;
  name: string;
  iconKey: string;
}

/**
 * Derives the type of a definition.
 * @param engine The definition's engine.
 * @param provider The definition's provider.
 * @returns The type to show.
 * @remarks Steps: HttpApi is REST API; Relational with a provider naming SQL Server is SQL Server; otherwise the engine name with the generic icon (unknown key).
 */
export function deriveType(engine: string | null | undefined, provider: string | null | undefined): DerivedType {
  if (engine === 'HttpApi') return { typeKey: 'rest-api', name: 'REST API', iconKey: 'rest-api' };
  if (engine === 'Relational' && /sql.?server|mssql/i.test(provider ?? '')) return { typeKey: 'sql-server', name: 'SQL Server', iconKey: 'sql-server' };
  if (engine === 'Mailbox') return { typeKey: 'mailbox', name: 'Mailbox (email)', iconKey: 'mailbox' };
  return { typeKey: engine ?? 'unknown', name: engine ? `${engine}${provider && provider !== 'generic' ? ` (${provider})` : ''}` : 'Unknown', iconKey: 'generic' };
}

/** The display names of the type keys the Console knows. */
const KEY_NAMES: Record<string, string> = { 'rest-api': 'REST API', 'sql-server': 'SQL Server', mailbox: 'Mailbox (email)' };

/**
 * The type for a server-supplied type key.
 * @param typeKey The summary's type key, or null/undefined when the server did not map one.
 * @returns The type to show.
 * @remarks Steps: a known key gets its name and icon; an unknown key gets the generic icon and the key text; none shows "Unknown".
 */
export function typeFromKey(typeKey: string | null | undefined): DerivedType {
  if (!typeKey) return { typeKey: 'unknown', name: 'Unknown', iconKey: 'generic' };
  const name = KEY_NAMES[typeKey];
  return name ? { typeKey, name, iconKey: typeKey } : { typeKey, name: typeKey, iconKey: 'generic' };
}

/**
 * The type as icon plus name.
 * @param props The derived type and the icon size.
 * @returns The decorative icon and the name as text.
 */
export function ConnectionTypeLabel({ type, size = 18 }: { type: DerivedType; size?: number }) {
  return (
    <span className="inline-flex items-center gap-1.5">
      <TypeIcon iconKey={type.iconKey} size={size} />
      <span>{type.name}</span>
    </span>
  );
}
