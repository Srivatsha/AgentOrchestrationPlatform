// File: EmailSendEditor.tsx
// The property form of the "Send email" step (build-send-email-step): Send from (a connection picked by name), To, Subject,
// Message with "Insert binding", Attach file (None, or a file of this run), and a folded "More options" group (Cc and Bcc side
// by side, Reply to, Format, If sending fails). NodePropertyEditor mounts it once, in place of the ordinary Input and Config
// sections, when a property carries the schema hint `picker: 'email'`.
//   * "Send from" lists only the connections the selected project is linked to with the Send email permission: a mailbox link
//     that is Approved or ChangeWaitingForApproval with `allowSend` true. The label is the connection's name; the saved value is
//     its id. A saved id that is not in the list stays visible with a warning, never silently dropped.
//   * Values are stored exactly in the server descriptor's forms: Format as plain/html, "If sending fails" as the existing
//     ContinueOnFailure words "true" (continue and record the error) or "false" (stop the run, the default).
//   * Attach file offers no list of the run's files: the Console has no such source while a workflow is being authored (the files
//     of a run exist only once it runs), so the file is a binding (a quick pick, or an earlier step's file output).
//   * Nothing here holds a login: the sign-in is issued by the Credential Broker at run time from the project's link.

import { useRef, useState, type ChangeEvent } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ProjectSideLinkRow } from '@/shared/api/IProjectLinksClient';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { AgentContracts } from '../../domain/dataMapping/agentContracts';
import { EMAIL_MAX_RECIPIENTS, EMAIL_SEND_KEYS as K, plainAddressCount } from '../../domain/nodeTypes/emailSendNodeType';
import type { NodeTypeRegistry } from '../../domain/nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../../domain/types';
import { useHubLoad } from '@/features/agent-hub/useHubLoad';
import { BindingPicker } from './BindingPicker';

/** Props of the Send email form. */
export interface EmailSendEditorProps {
  readonly node: GraphNode;
  readonly onPropertyChange: (key: string, value: string) => void;
  readonly graph?: WorkflowGraph;
  readonly registry?: NodeTypeRegistry;
  readonly assets?: readonly AssetSummary[];
  readonly agentContracts?: AgentContracts;
  /** The project the workflow belongs to; without one no connection can be offered. */
  readonly projectId?: string | null;
}

const fieldClass = 'rounded-sm border border-border bg-surface px-2 py-1 text-sm text-ink';
const labelClass = 'text-xs text-ink-soft';
const helpClass = 'text-xs text-ink-muted';
const errorClass = 'rounded-sm bg-danger-tint px-2 py-1 text-xs text-danger';

/**
 * Picks the links a Send email step may use.
 * @param rows The project's links.
 * @returns The mailbox links that are Approved or waiting for a change approval and allow sending, by connection name.
 * @remarks Steps: keep typeKey "mailbox"; keep status Approved or ChangeWaitingForApproval (the approved revision still runs); keep allowSend true; sort by name.
 */
export function sendableConnections(rows: readonly ProjectSideLinkRow[]): { id: string; name: string }[] {
  return rows
    .filter((r) => r.connection.typeKey === 'mailbox' && (r.status === 'Approved' || r.status === 'ChangeWaitingForApproval') && r.allowSend === true)
    .map((r) => ({ id: r.connection.id, name: r.connection.name }))
    .sort((a, b) => a.name.localeCompare(b.name));
}

/**
 * One bindable text property: label, control, "Insert binding" and its hint.
 * @param props The key, label, whether it is multi-line, the hint and the shared editor props.
 * @returns The field block.
 * @remarks Steps: the control is an input or textarea; Insert binding puts the binding at the caret (or at the end).
 */
function BindableText({ node, propKey, label, multiline = false, required = false, hint, placeholder, quickPicks, onPropertyChange, graph, registry, assets, agentContracts }: EmailSendEditorProps & { propKey: string; label: string; multiline?: boolean; required?: boolean; hint?: string; placeholder?: string; quickPicks?: 'file' }) {
  const inputId = `prop-${node.nodeId}-${propKey}`;
  const ref = useRef<HTMLInputElement | HTMLTextAreaElement | null>(null);
  const value = node.properties[propKey] ?? '';
  /** Inserts a binding at the caret. */
  const insert = (text: string) => {
    const start = ref.current?.selectionStart ?? value.length;
    const end = ref.current?.selectionEnd ?? value.length;
    onPropertyChange(propKey, value.slice(0, start) + text + value.slice(end));
  };
  return (
    <div className="flex flex-col gap-1">
      <label htmlFor={inputId} className={labelClass}>
        {label}
        {required && <span className="text-danger"> *</span>}
      </label>
      {multiline ? (
        <textarea id={inputId} ref={(el) => { ref.current = el; }} value={value} rows={5} className={fieldClass} onChange={(e: ChangeEvent<HTMLTextAreaElement>) => onPropertyChange(propKey, e.target.value)} />
      ) : (
        <input id={inputId} ref={(el) => { ref.current = el; }} type="text" value={value} placeholder={placeholder} className={fieldClass} onChange={(e: ChangeEvent<HTMLInputElement>) => onPropertyChange(propKey, e.target.value)} />
      )}
      {graph && registry && <BindingPicker graph={graph} registry={registry} nodeId={node.nodeId} assets={assets} contracts={agentContracts} describedBy={inputId} quickPicks={quickPicks} onInsert={insert} />}
      {required && value.trim() === '' && (
        <p className={errorClass} role="alert" data-testid={`prop-${node.nodeId}-${propKey}-required`}>
          {propKey === K.to ? 'Enter at least one address.' : 'Enter a subject.'}
        </p>
      )}
      {hint && <p className={helpClass}>{hint}</p>}
    </div>
  );
}

/**
 * The Send email form.
 * @param props The node, the change callback, the graph pieces the binding picker needs and the project.
 * @returns Send from, To, Subject, Message, Attach file and the folded More options.
 * @remarks
 * Steps:
 * 1. Load the project's links once and keep the sendable mailbox connections for the Send from list.
 * 2. Draw Send from (by name), To, Subject, Message and Attach file; Attach file's None clears the value.
 * 3. Draw the folded More options: Cc and Bcc, Reply to, Format and If sending fails.
 * 4. Count the plain-text addresses of To, Cc and Bcc and warn above the bound of 100 (bindings are counted when the step runs).
 */
export function EmailSendEditor(props: EmailSendEditorProps) {
  const { node, onPropertyChange, projectId } = props;
  const { projectLinksClient } = useClients();
  const [attachMode, setAttachMode] = useState<'none' | 'file'>((node.properties[K.attachment] ?? '').trim() === '' ? 'none' : 'file');
  const load = useHubLoad(() => (projectId ? projectLinksClient.listForProject(projectId) : Promise.resolve([] as ProjectSideLinkRow[])), [projectLinksClient, projectId]);
  const options = load.state.status === 'ready' ? sendableConnections(load.state.data) : [];
  const connectionId = node.properties[K.connection] ?? '';
  const known = options.some((o) => o.id === connectionId);
  const loaded = load.state.status === 'ready';
  const total = plainAddressCount(node.properties[K.to]) + plainAddressCount(node.properties[K.cc]) + plainAddressCount(node.properties[K.bcc]);
  const format = node.properties[K.format] ?? 'plain';
  const onFailure = node.properties[K.onFailure] === 'true' ? 'true' : 'false';
  const sendFromId = `prop-${node.nodeId}-${K.connection}`;

  return (
    <div className="flex flex-col gap-3" data-testid="email-send-editor">
      <div className="flex flex-col gap-1">
        <label htmlFor={sendFromId} className={labelClass}>
          Send from<span className="text-danger"> *</span>
        </label>
        <select id={sendFromId} value={connectionId} className={fieldClass} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(K.connection, e.target.value)}>
          <option value="">Choose a connection</option>
          {connectionId !== '' && loaded && !known && <option value={connectionId}>Not available to this project</option>}
          {options.map((o) => (
            <option key={o.id} value={o.id}>
              {o.name}
            </option>
          ))}
        </select>
        {!projectId && <p className={helpClass}>Open this workflow from a project to choose a connection.</p>}
        {projectId && load.state.status === 'loading' && <p className={helpClass}>Loading connections...</p>}
        {load.state.status === 'error' && (
          <p className={errorClass} role="alert">
            The connections could not be loaded.
          </p>
        )}
        {loaded && options.length === 0 && (
          <p className={helpClass} data-testid="email-no-connections">
            No connection can send for this project yet. Link a mailbox connection to the project and tick Send email on the link.
          </p>
        )}
        {loaded && connectionId !== '' && !known && (
          <p className={errorClass} role="alert" data-testid="email-connection-unavailable">
            This project is not allowed to send from the saved connection. Choose another, or ask for Send email on the link.
          </p>
        )}
        {connectionId === '' && (
          <p className={errorClass} role="alert" data-testid={`prop-${node.nodeId}-${K.connection}-required`}>
            Choose the connection to send from.
          </p>
        )}
        <p className={helpClass}>The sign-in comes from the project&apos;s link, never from the workflow.</p>
      </div>

      <BindableText {...props} propKey={K.to} label="To" required hint={`Addresses or bindings separated by ";". To, Cc and Bcc together may hold at most ${EMAIL_MAX_RECIPIENTS} addresses.`} placeholder="ap-team@example.com; {{input.requesterEmail}}" />
      <BindableText {...props} propKey={K.subject} label="Subject" required />
      <BindableText {...props} propKey={K.body} label="Message" multiline />

      <div className="flex flex-col gap-1">
        <label htmlFor={`prop-${node.nodeId}-attach-mode`} className={labelClass}>
          Attach file
        </label>
        <select
          id={`prop-${node.nodeId}-attach-mode`}
          value={attachMode}
          className={fieldClass}
          onChange={(e: ChangeEvent<HTMLSelectElement>) => {
            const next = e.target.value === 'file' ? 'file' : 'none';
            setAttachMode(next);
            if (next === 'none') onPropertyChange(K.attachment, '');
          }}
        >
          <option value="none">None</option>
          <option value="file">A file from this run</option>
        </select>
        {attachMode === 'file' && <BindableText {...props} propKey={K.attachment} label="File" quickPicks="file" placeholder="Pick the file, for example an earlier step's file" hint="A file that belongs to this run, at most 10 MB. Choose it with Insert binding." />}
      </div>

      <details className="rounded-sm border border-line px-2 py-1" data-testid="email-more-options">
        <summary className="cursor-pointer text-xs font-semibold text-ink-soft">More options</summary>
        <div className="mt-2 flex flex-col gap-3">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <BindableText {...props} propKey={K.cc} label="Cc" />
            <BindableText {...props} propKey={K.bcc} label="Bcc" />
          </div>
          <BindableText {...props} propKey={K.replyTo} label="Reply to" />
          <div className="flex flex-col gap-1">
            <label htmlFor={`prop-${node.nodeId}-${K.format}`} className={labelClass}>
              Format
            </label>
            <select id={`prop-${node.nodeId}-${K.format}`} value={format} className={fieldClass} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(K.format, e.target.value)}>
              <option value="plain">Plain text</option>
              <option value="html">HTML</option>
            </select>
            {format === 'html' && <p className={helpClass}>HTML is cleaned before it is sent, and a plain-text version is added. A value inserted by a binding is encoded.</p>}
          </div>
          <div className="flex flex-col gap-1">
            <label htmlFor={`prop-${node.nodeId}-${K.onFailure}`} className={labelClass}>
              If sending fails
            </label>
            <select id={`prop-${node.nodeId}-${K.onFailure}`} value={onFailure} className={fieldClass} onChange={(e: ChangeEvent<HTMLSelectElement>) => onPropertyChange(K.onFailure, e.target.value)}>
              <option value="false">Stop the run</option>
              <option value="true">Continue and record the error</option>
            </select>
            <p className={helpClass}>Never retried automatically, so a person never gets the same email twice.</p>
          </div>
        </div>
      </details>

      {total > EMAIL_MAX_RECIPIENTS && (
        <p className={errorClass} role="alert" data-testid="email-too-many">
          {`${total} addresses are listed. To, Cc and Bcc together may hold at most ${EMAIL_MAX_RECIPIENTS}.`}
        </p>
      )}
    </div>
  );
}
