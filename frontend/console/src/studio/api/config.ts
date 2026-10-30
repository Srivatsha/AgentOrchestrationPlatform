// File: config.ts
// Base URL for the one Studio client that cannot go through Console's `/api` Vite proxy
// (vite.config.ts), because that proxy only forwards to the Web API Gateway -- the Workflow
// Registry Api is a different service on a different port. The Registry's own CORS policy
// (AgentPlatform.WorkflowRegistry.Api/Program.cs's BrowserClientsCorsPolicy) already allows
// Console's origin (http://localhost:5174) by name, so a same-origin proxy hop isn't required
// here the way it is for the Gateway.
export const WORKFLOW_REGISTRY_BASE_URL = import.meta.env.VITE_WORKFLOW_REGISTRY_URL || 'http://localhost:5130';
