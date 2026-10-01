// File: config.ts
// Base URLs for the two real backend services Studio calls directly: the Web API Gateway (for the
// connector-catalog palette seed and dev-only auth tokens) and the Workflow Registry (for the real
// save-draft publish endpoint - per build-workflow-registry's own Do-not list, "Studio... calls
// this service's API" directly, never the Gateway, for registry writes). Neither
// AgentPlatform.WebApiGateway.Api nor AgentPlatform.WorkflowRegistry.Api's own launchSettings.json
// fixes a canonical local dev port as of this chunk's build (the Gateway ships no launchSettings
// file at all) - these defaults are therefore a documented placeholder, overridable per-environment
// via Vite env vars, not a hardcoded assumption this chunk treats as load-bearing.

/** Reads a Vite env var with a fallback, trimming a trailing slash so callers can always do `${base}/api/...`. */
function readBaseUrl(envKey: string, fallback: string): string {
  const raw = (import.meta.env[envKey] as string | undefined) ?? fallback;
  return raw.endsWith('/') ? raw.slice(0, -1) : raw;
}

/** Base URL for AgentPlatform.WebApiGateway.Api - connector-catalog and dev-auth. */
export const WEB_API_GATEWAY_BASE_URL = readBaseUrl('VITE_WEB_API_GATEWAY_BASE_URL', 'http://localhost:5080');

/** Base URL for AgentPlatform.WorkflowRegistry.Api - the real save-draft publish endpoint. */
export const WORKFLOW_REGISTRY_BASE_URL = readBaseUrl('VITE_WORKFLOW_REGISTRY_BASE_URL', 'http://localhost:5130');
