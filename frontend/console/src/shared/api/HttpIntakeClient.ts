/**
 * File: HttpIntakeClient.ts
 * Added 2026-11-20 (build-email-intake). The real `IIntakeClient` over the Gateway routes
 * `api/v1/projects/{projectId}/intakes...` and `api/v1/connections/{id}/...mailbox...`, through the shared `apiFetch` (bearer
 * token, same-origin `/api` proxy). Bodies carry only what the user chose: the project is in the route and the tenant, user
 * and acting account come from the token, never from the body.
 */
import { apiFetch } from './httpClient';
import type { IIntakeClient, IntakeMessageState, IntakeMessageView, IntakeView, IntakeWriteInput, MailboxDetails, MailboxJob } from './IIntakeClient';

/** Encodes one path segment. */
const seg = (id: string) => encodeURIComponent(id);

/** The intake routes of a project. */
const intakes = (projectId: string) => `/api/v1/projects/${seg(projectId)}/intakes`;

/** HTTP-backed `IIntakeClient`. */
export class HttpIntakeClient implements IIntakeClient {
  /**
   * Lists a project's intakes.
   * @param projectId The project.
   * @returns The intakes with their last cycle.
   */
  listIntakes(projectId: string): Promise<IntakeView[]> {
    return apiFetch<IntakeView[]>(intakes(projectId));
  }

  /**
   * Creates an intake (stopped).
   * @param projectId The project.
   * @param input The settings.
   * @returns The new intake.
   */
  createIntake(projectId: string, input: IntakeWriteInput): Promise<IntakeView> {
    return apiFetch<IntakeView>(intakes(projectId), { method: 'POST', body: input });
  }

  /**
   * Updates a stopped or paused intake.
   * @param projectId The project.
   * @param intakeId The intake.
   * @param input The settings.
   * @returns The intake.
   */
  updateIntake(projectId: string, intakeId: string, input: IntakeWriteInput): Promise<IntakeView> {
    return apiFetch<IntakeView>(`${intakes(projectId)}/${seg(intakeId)}`, { method: 'PUT', body: input });
  }

  /**
   * Deletes an intake that has no messages.
   * @param projectId The project.
   * @param intakeId The intake.
   */
  async deleteIntake(projectId: string, intakeId: string): Promise<void> {
    await apiFetch<void>(`${intakes(projectId)}/${seg(intakeId)}`, { method: 'DELETE' });
  }

  /**
   * Starts an intake.
   * @param projectId The project.
   * @param intakeId The intake.
   * @returns The intake, Running.
   */
  startIntake(projectId: string, intakeId: string): Promise<IntakeView> {
    return apiFetch<IntakeView>(`${intakes(projectId)}/${seg(intakeId)}/start`, { method: 'POST' });
  }

  /**
   * Stops an intake.
   * @param projectId The project.
   * @param intakeId The intake.
   * @returns The intake, Stopped.
   */
  stopIntake(projectId: string, intakeId: string): Promise<IntakeView> {
    return apiFetch<IntakeView>(`${intakes(projectId)}/${seg(intakeId)}/stop`, { method: 'POST' });
  }

  /**
   * Lists recent messages of an intake.
   * @param projectId The project.
   * @param intakeId The intake.
   * @param options An optional state filter and page size.
   * @returns Message rows: states, reason codes, sender domain and counts.
   */
  listMessages(projectId: string, intakeId: string, options: { state?: IntakeMessageState; take?: number } = {}): Promise<IntakeMessageView[]> {
    const query = new URLSearchParams();
    if (options.state) query.set('state', options.state);
    if (options.take) query.set('take', String(options.take));
    const text = query.toString();
    return apiFetch<IntakeMessageView[]>(`${intakes(projectId)}/${seg(intakeId)}/messages${text ? `?${text}` : ''}`);
  }

  /**
   * Reads a revision's mailbox details.
   * @param connectionId The connection.
   * @param revisionId The revision.
   * @returns The details (no secret member exists).
   */
  getMailboxDetails(connectionId: string, revisionId: string): Promise<MailboxDetails> {
    return apiFetch<MailboxDetails>(`/api/v1/connections/${seg(connectionId)}/revisions/${seg(revisionId)}/mailbox-details`);
  }

  /**
   * Saves the Draft revision's mailbox details.
   * @param connectionId The connection.
   * @param details The details.
   * @returns The normalised details.
   */
  putMailboxDetails(connectionId: string, details: MailboxDetails): Promise<MailboxDetails> {
    return apiFetch<MailboxDetails>(`/api/v1/connections/${seg(connectionId)}/draft/mailbox-details`, { method: 'PUT', body: details });
  }

  /**
   * Requests a mailbox Test or Discover job.
   * @param connectionId The connection.
   * @param kind test, discover or sendTest (a test email to the signed-in user's own address; no recipient is sent).
   * @returns The Pending job (202).
   */
  requestMailboxJob(connectionId: string, kind: 'test' | 'discover' | 'sendTest'): Promise<MailboxJob> {
    return apiFetch<MailboxJob>(`/api/v1/connections/${seg(connectionId)}/mailbox-jobs`, { method: 'POST', body: { kind } });
  }

  /**
   * Reads a mailbox job.
   * @param connectionId The connection.
   * @param jobId The job.
   * @returns Its state, result code, capabilities and folders.
   */
  getMailboxJob(connectionId: string, jobId: string): Promise<MailboxJob> {
    return apiFetch<MailboxJob>(`/api/v1/connections/${seg(connectionId)}/mailbox-jobs/${seg(jobId)}`);
  }
}
