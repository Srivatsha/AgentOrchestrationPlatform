// File: config.ts
// Base URLs for Studio and Release clients. The platform has ONE API (the Platform API, port 5000): the Web API Gateway,
// Workflow Registry and Approvals routes are all served by it, so every client calls the same origin through Console's
// `/api` Vite proxy (vite.config.ts) and there is no separate Registry or Approvals address any more.
//
// API_BASE_URL is the prefix of every request the Console makes: empty, meaning same-origin (`/api/...`), which the Vite dev
// server proxies to the Platform API and a real deployment serves from the same reverse proxy.
// PUBLIC_API_URL is only for DISPLAY: the absolute address an external caller (a webhook sender) should POST to. It is the
// Platform API's own address (VITE_GATEWAY_URL, default http://localhost:5000), never a Console route.
export const API_BASE_URL = '';
export const PUBLIC_API_URL = import.meta.env.VITE_GATEWAY_URL || 'http://localhost:5000';
