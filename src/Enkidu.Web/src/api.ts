import type { Models } from './models';
import type { Skill } from './skills';

/** What the service said was wrong, written for the user. */
export class Refusal extends Error {}

/** What to tell the user about a failure. */
export function said(failure: unknown): string {
  // The browser's own words for what it could not do, such as to read a picture.
  if (failure instanceof Refusal || failure instanceof DOMException) {
    return failure.message;
  }

  return 'Enkidu cannot be reached. Check the connection and try again.';
}

/** Sent on the window when the service says the browser is no longer signed in. */
export const signedOut = 'signed-out';

export interface Status {
  version: string;
}

export interface Conversation {
  id: string;
  title: string | null;
  preview: string | null;
  updatedAt: string;
  model: string | null;
  snippet: string | null;
  agentId: string | null;
  spaceId: string | null;
  running: boolean;
  archivedAt: string | null;
  reasoning: string | null;
}

export interface Image {
  id: string;
  mediaType: string;
}

export interface Message {
  id: string;
  turnId: string;
  role: 'user' | 'assistant' | 'tool';
  content: string;
  toolCalls?: { id: string; name: string; arguments: string }[] | null;
  failed?: boolean;
  images?: Image[] | null;
}

export interface Detail {
  summary: Conversation;
  messages: Message[];
  lastEventSeq: number;
  active: { turnId: string; followAfter: number } | null;
  /** How full the model's room is; said only when one chat is read. */
  context?: { tokens: number; window: number } | null;
}

export interface ApprovalRequest {
  approvalId: string;
  tool: string;
  summary: string;
  agent?: string | null;
  canGrant: boolean;
}

/** A question waiting for the user anywhere in the service. */
export interface Pending extends ApprovalRequest {
  conversationId: string;
  kind: 'approval' | 'question';
  task: string | null;
  expiresAt: string | null;
}

export interface Named {
  id: string;
  name: string;
  description: string;
  orchestrator?: boolean;
  space?: string | null;
  /** An agent's own model; null where it takes the default. */
  model?: string | null;
}

export interface Run {
  id: string;
  status: 'queued' | 'running' | 'completed' | 'failed' | 'skipped' | 'stopped';
  reason: string | null;
  conversationId: string | null;
  endedAt: string | null;
  costUsd: number | null;
}

export interface Task {
  id: string;
  name: string;
  status: 'held' | 'released' | 'done';
  cron: string | null;
  nextDue: string | null;
  lastRun: Run | null;
  waitingApprovals: number;
  missed: boolean;
}

export interface Tasks {
  items: Task[];
  problems: { name: string; reason: string }[];
}

export interface Device {
  name: string;
  addedAt: string;
  lastUsedAt: string;
  current: boolean;
}

export interface PushState {
  publicKey: string;
  on: boolean;
  details: boolean;
}

/** A file an agent made. */
export interface Made {
  id: string;
  name: string;
  sizeBytes: number;
  state: string;
}

export type Answer = 'yes' | 'no' | 'yes_for_chat' | 'reply';

/** The tool whose "approval" is a question, answered in words. */
export const askUser = 'ask_user';

const chat = (id: string) => `/v1/conversations/${id}`;

/** The status of the service, or null when this browser is not signed in. */
export async function status(): Promise<Status | null> {
  const response = await fetch('/v1/status');
  if (response.status === 401) {
    window.dispatchEvent(new Event(signedOut));
    return null;
  }

  return (await read(response)) as Status;
}

async function get<T>(path: string): Promise<T> {
  return (await read(await fetch(path))) as T;
}

export async function post<T = unknown>(path: string, body?: unknown): Promise<T> {
  return (await read(
    await fetch(path, {
      method: 'POST',
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    }),
  )) as T;
}

/** The chats of the list, or the archived ones; with words, those of them that say them. */
export async function conversations(query = '', archived = false): Promise<Conversation[]> {
  const asked = new URLSearchParams();
  if (query) {
    asked.set('query', query);
  }

  if (archived) {
    asked.set('archived', 'only');
  }

  return (await get<{ items: Conversation[] }>(`/v1/conversations${asked.size ? `?${asked}` : ''}`)).items;
}

/** What to change of a chat; an empty model or level goes back to the default. */
export interface Change {
  title?: string;
  archived?: boolean;
  model?: string;
  reasoning?: string;
}

export async function change(id: string, asked: Change): Promise<Conversation> {
  return (await read(
    await fetch(chat(id), { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(asked) }),
  )) as Conversation;
}

export async function removeChat(id: string): Promise<void> {
  await read(await fetch(chat(id), { method: 'DELETE' }));
}

export const exportUrl = (id: string) => `${chat(id)}/export`;

export interface Compacted {
  compacted: boolean;
  turns: number;
  tokensBefore: number;
  tokensAfter: number;
}

export const compact = (id: string) => post<Compacted>(`${chat(id)}/compact`);

export const models = () => get<Models>('/v1/models');

export const skillsOf = async (spaceId: string | null) =>
  (await get<{ items: Skill[] }>(`/v1/skills${spaceId ? `?spaceId=${spaceId}` : ''}`)).items;

export const conversation = (id: string) => get<Detail>(chat(id));

export const create = (spaceId: string | null, agentId: string | null) =>
  post<{ id: string }>('/v1/conversations', { spaceId, agentId });

export const send = (id: string, content: string, images?: { mediaType: string; data: string }[]) =>
  post(`${chat(id)}/messages`, { content, images });

/** Keeps a file in the chat's folder, and gives the line a message carries to say where it is. */
export async function upload(id: string, file: File): Promise<string> {
  const response = await fetch(`${chat(id)}/files?name=${encodeURIComponent(file.name)}`, { method: 'POST', body: file });
  return ((await read(response)) as { note: string }).note;
}

export const madeIn = async (id: string) => (await get<{ items: Made[] }>(`/v1/files?conversationId=${id}`)).items;

export const stop = (id: string, turnId: string) => post(`${chat(id)}/turns/${turnId}/cancel`);

export const answer = (id: string, approvalId: string, choice: Answer, text?: string) =>
  post(`${chat(id)}/approvals/${approvalId}`, { answer: choice, text });

export const eventsUrl = (id: string, after: number) => `${chat(id)}/events?after=${after}`;

/**
 * Follows an event stream until the returned function is called. The browser tries a broken connection again by itself, but
 * gives up on a refusal, which what serves HTTPS answers with while the service restarts, so that is tried again here.
 * The address is asked for each time, to say what was already seen.
 */
export function follow(
  url: () => string,
  types: string[],
  take: (event: MessageEvent<string>) => void,
  offline?: (now: boolean) => void,
): () => void {
  let source: EventSource;
  let again: ReturnType<typeof setTimeout> | undefined;
  const open = () => {
    source = new EventSource(url());
    for (const type of types) {
      source.addEventListener(type, take);
    }

    source.onopen = () => offline?.(false);
    source.onerror = () => {
      offline?.(true);
      if (source.readyState === EventSource.CLOSED) {
        // Asking says whether it is the sign-in that ended, which leaves this screen.
        void status().catch(() => {});
        again = setTimeout(open, 5000);
      }
    };
  };
  open();
  return () => {
    clearTimeout(again);
    source.close();
  };
}

export const imageUrl = (conversationId: string, imageId: string) => `${chat(conversationId)}/images/${imageId}`;

export const pending = async () => (await get<{ items: Pending[] }>('/v1/approvals?pending')).items;

export const tasks = () => get<Tasks>('/v1/tasks');

export const runsEndedAfter = async (time: Date) =>
  (await get<{ items: { task: string; run: Run }[] }>(`/v1/runs?endedAfter=${encodeURIComponent(time.toISOString())}`)).items;

export const devices = async () => (await get<{ devices: Device[] }>('/v1/web')).devices;

export async function removeDevice(name: string): Promise<void> {
  await read(await fetch(`/v1/web/devices?name=${encodeURIComponent(name)}`, { method: 'DELETE' }));
}

export const pushState = () => get<PushState>('/v1/web/push');

export async function savePush(subscription: PushSubscriptionJSON, details: boolean): Promise<void> {
  await read(
    await fetch('/v1/web/push', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ endpoint: subscription.endpoint, ...subscription.keys, details }),
    }),
  );
}

export async function removePush(): Promise<void> {
  await read(await fetch('/v1/web/push', { method: 'DELETE' }));
}

export const agents = async (spaceId: string | null) =>
  (await get<{ items: Named[] }>(`/v1/agents${spaceId ? `?spaceId=${spaceId}` : ''}`)).items;

export const spaces = async () => (await get<{ items: Named[] }>('/v1/spaces')).items;

async function read(response: Response): Promise<unknown> {
  if (response.ok) {
    // A change that was taken may answer with nothing.
    const text = await response.text();
    return text ? (JSON.parse(text) as unknown) : undefined;
  }

  if (response.status === 401) {
    window.dispatchEvent(new Event(signedOut));
    throw new Refusal('Signed out. Sign in again.');
  }

  if (response.status === 429) {
    throw new Refusal('Too many attempts. Wait a minute and try again.');
  }

  const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
  throw new Refusal(problem?.detail ?? `Enkidu answered ${response.status}.`);
}
