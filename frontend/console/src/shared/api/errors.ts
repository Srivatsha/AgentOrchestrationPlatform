/**
 * File: errors.ts
 * The one error type every client interface throws on a non-2xx response, so callers (hooks,
 * components) can branch on `status`/`kind` instead of parsing a raw `Response` themselves.
 */

/** Coarse classification layered on top of the raw HTTP status, used for UI branching. */
export type ApiErrorKind =
  | 'already-resolved' // 409 on approval resolve -- an expected race, not a failure
  | 'service-unavailable' // 503 -- a real backing service isn't wired up yet
  | 'not-found' // 404
  | 'forbidden' // 403 -- a server-side RBAC denial (the UI guard is advisory only)
  | 'unauthenticated' // 401
  | 'validation' // 400 / 422
  | 'network' // fetch itself failed (offline, DNS, CORS, etc.)
  | 'unknown';

/** One validation problem the server listed on a 400 (code, JSON path and a masked message). */
export interface ApiErrorItem {
  code: string;
  path: string;
  message: string;
}

/**
 * Thrown by every `IWorkflowRunReadClient`/`IApprovalClient` implementation on failure. Carries
 * enough structure that a component can render "already handled" for a 409 without the client
 * layer leaking a raw `Response` or exception message into UI code.
 */
export class ApiError extends Error {
  public readonly status: number | null;
  public readonly kind: ApiErrorKind;
  /** Machine-readable ProblemDetails `code` extension when the server sent one (e.g. `LastAdmin`), else null. */
  public readonly code: string | null;
  /** Machine-readable ProblemDetails `category` extension (e.g. `KeyStorageNotConfigured`), else null. Branch on it; never display it. */
  public readonly category: string | null;
  /** The ProblemDetails `field` extension of a 400 that names the input at fault (a login's username or password), else null. */
  public field: string | null = null;
  /** The ProblemDetails `detail` text when the server sent one (for a 400 it lists what was invalid), else null. */
  public detail: string | null = null;
  /** Per-path validation problems of a 400 that carries an `errors` list (a connector manifest or import), else empty. Texts are server-worded and never hold a secret value. */
  public errors: ApiErrorItem[] = [];
  /** The ProblemDetails `message` extension (a plain sentence the server worded, e.g. a send-test refusal) when present, else null. Safe to show as is. */
  public problemMessage: string | null = null;
  /** The tools a refusal names (the `tools` problem extension of an agent publish 409: TOOLS_NOT_PUBLISHED / TOOLS_NOT_IN_DRAFT); ids and names only, else empty. */
  public tools: { toolId: string; name: string }[] = [];

  /**
   * Builds a typed API error from an HTTP response (or a network-level failure).
   * @param message Human-readable message, safe to show directly in an error state.
   * @param status The HTTP status code, or `null` if the request never reached the server.
   * @param kind The coarse classification used for UI branching.
   * @param code The server's machine-readable error code, when present.
   * @param category The server's machine-readable error category, when present.
   */
  constructor(message: string, status: number | null, kind: ApiErrorKind, code: string | null = null, category: string | null = null) {
    super(message);
    this.code = code;
    this.category = category;
    this.name = 'ApiError';
    this.status = status;
    this.kind = kind;
  }

  /**
   * Classifies a `Response` into an `ApiError`, reading the ProblemDetails `title` the gateway's
   * `Problem(...)` helper always populates when present.
   * @param response The failed response (status outside 200-299).
   * @returns A constructed `ApiError` describing it.
   * @remarks
   * Steps:
   * 1. Attempt to parse a ProblemDetails JSON body for a human-readable `title` and the optional `code` extension.
   * 2. Map the status code to an `ApiErrorKind` the UI already knows how to render.
   * 3. Fall back to the response's status text if no ProblemDetails body is present.
   */
  static async fromResponse(response: Response): Promise<ApiError> {
    let title: string | null = null;
    let code: string | null = null;
    let category: string | null = null;
    let detail: string | null = null;
    let field: string | null = null;
    let errors: ApiErrorItem[] = [];
    let tools: { toolId: string; name: string }[] = [];
    let problemMessage: string | null = null;
    try {
      const body = (await response.clone().json()) as { title?: string; code?: string; message?: string; category?: string; field?: string; detail?: string; errors?: unknown; tools?: unknown };
      problemMessage = typeof body?.message === 'string' ? body.message : null;
      if (Array.isArray(body?.tools)) {
        tools = (body.tools as Array<{ toolId?: unknown; name?: unknown }>)
          .filter((t) => t && typeof t.toolId === 'string' && typeof t.name === 'string')
          .map((t) => ({ toolId: String(t.toolId), name: String(t.name) }));
      }
      title = body?.title ?? null;
      detail = typeof body?.detail === 'string' ? body.detail : null;
      code = typeof body?.code === 'string' ? body.code : null;
      category = typeof body?.category === 'string' ? body.category : null;
      field = typeof body?.field === 'string' ? body.field : null;
      if (body?.errors && !Array.isArray(body.errors) && typeof body.errors === 'object') {
        // An ASP.NET validation problem: { field: [code, ...] } (email intake). Each code becomes one item whose path is the field.
        for (const [field, codes] of Object.entries(body.errors as Record<string, unknown>)) {
          if (Array.isArray(codes)) for (const c of codes) if (typeof c === 'string') errors.push({ code: c, path: field, message: c });
        }
      } else if (Array.isArray(body?.errors)) {
        errors = (body.errors as Array<Partial<ApiErrorItem>>)
          .filter((e) => e && typeof e.message === 'string')
          .map((e) => ({ code: String(e.code ?? ''), path: String(e.path ?? ''), message: String(e.message) }));
      }
    } catch {
      // Not a JSON/ProblemDetails body -- fall through to the generic message below.
    }

    const kind = ApiError.kindForStatus(response.status);
    const error = new ApiError(title ?? response.statusText ?? `Request failed (${response.status})`, response.status, kind, code, category);
    error.detail = detail;
    error.field = field;
    error.errors = errors;
    error.tools = tools;
    error.problemMessage = problemMessage;
    return error;
  }

  /** Maps a raw HTTP status to the coarse `ApiErrorKind` the UI branches on. */
  private static kindForStatus(status: number): ApiErrorKind {
    switch (status) {
      case 401:
        return 'unauthenticated';
      case 403:
        return 'forbidden';
      case 404:
        return 'not-found';
      case 409:
        return 'already-resolved';
      case 503:
        return 'service-unavailable';
      case 400:
      case 422:
        return 'validation';
      default:
        return 'unknown';
    }
  }
}
