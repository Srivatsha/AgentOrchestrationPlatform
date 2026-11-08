/**
 * File: AppFooter.tsx
 * The application footer under every authenticated page: product name, version (and build when
 * known), environment, an "All systems" status placeholder and a Docs link. Values come from
 * `readAppInfo` (build-time env), never literals. The status indicator is deliberately a neutral
 * placeholder, not a green "healthy" claim: `build-operations-console` will wire real service health
 * into it later, and until then the UI must not assert health it does not know.
 */
import { readAppInfo, type AppInfo } from './appInfo';

/**
 * Renders the footer.
 * @param info Build info; defaults to the live build's (`readAppInfo()`), overridable for tests and the style guide.
 */
export function AppFooter({ info = readAppInfo() }: { info?: AppInfo }) {
  return (
    <footer className="flex h-footer flex-none items-center gap-4 border-t border-line bg-surface px-4 text-xs text-ink-soft">
      <span className="truncate">
        {info.productName} <span title="Version">{/^\d/.test(info.version) ? `v${info.version}` : info.version}</span>
        {info.build && <span className="hidden sm:inline" title="Build"> ({info.build})</span>}
      </span>
      <span className="hidden sm:inline" title="Environment">
        {info.environment}
      </span>
      <span
        className="ml-auto inline-flex items-center gap-1.5"
        title="Placeholder: live service health arrives with the operations console"
      >
        <span className="h-1.5 w-1.5 rounded-full bg-ink-muted" aria-hidden="true" />
        All systems
        <span className="sr-only"> (status not connected yet)</span>
      </span>
      {info.docsUrl ? (
        <a href={info.docsUrl} target="_blank" rel="noreferrer" className="rounded-sm hover:text-ink hover:underline">
          Docs
        </a>
      ) : (
        <span className="text-ink-muted" title="No documentation link is configured for this build">
          Docs
        </span>
      )}
    </footer>
  );
}
