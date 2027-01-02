import type { Page, PageOf } from './pages';
import type { Models } from './models';
import type { Skill } from './skills';
import type { ServerEntry } from './connectionFields';
import { placeQuery } from './placeQuery';

/** What the service said was wrong, written for the user, with its code where it gave one. */
export class Refusal extends Error {
  code?: string;

  constructor(message: string, code?: string) {
    super(message);
    this.code = code;
  }
}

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
  home?: string | null;
  sandbox?: { mode: string; network: boolean; available: boolean; reason: string | null; memoryMb: number } | null;
  timeZone?: { id: string; set: boolean } | null;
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
  /** Whether turns before the first of the messages were left out. */
  earlier: boolean;
}

export interface ApprovalRequest {
  approvalId: string;
  tool: string;
  summary: string;
  agent?: string | null;
  canGrant: boolean;
  /** The answers a question offers; none when it is answered only in words. */
  choices?: Choices | null;
}

export interface Choices {
  options: { label: string; detail: string | null }[];
  several: boolean;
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

export interface Agent extends Named {
  reasoning: string | null;
}

export interface Space extends Named {
  lead: string | null;
  workingDirectory: string | null;
  /** auto, required or off where the space says; null leaves it to the server's configuration. */
  sandbox: string | null;
  sandboxNetwork: boolean | null;
}

/** What a space's or an agent's file says, or what to write in it. */
export interface Definition {
  name?: string;
  description?: string;
  instructions?: string;
  lead?: string | null;
  workingFolder?: string | null;
  model?: string | null;
  reasoning?: string | null;
  tools?: string[] | null;
  delegatesTo?: string[] | null;
  delegatesToSpaces?: string[] | null;
  /** Fields to take out, by the names the file gives them. */
  unset?: string[];
}

export type Kind = 'spaces' | 'agents';

/** The entries of a list, and what was left out of it with the reason. */
export interface Listed<T> {
  items: T[];
  problems: { folder: string; reason: string }[];
}

export interface Run {
  id: string;
  status: 'queued' | 'running' | 'completed' | 'failed' | 'skipped' | 'stopped';
  reason: string | null;
  conversationId: string | null;
  createdAt: string;
  endedAt: string | null;
  costUsd: number | null;
  /** Said only where a task's runs are listed. */
  files?: string[] | null;
}

export interface Task {
  id: string;
  name: string;
  title: string;
  prompt: string;
  status: 'held' | 'released' | 'done';
  /** By name; null leaves the lead agent to choose. */
  agent: string | null;
  space: string | null;
  cron: string | null;
  /** yyyy-MM-ddTHH:mm:ss in the task's time zone. */
  at: string | null;
  /** null is the server's own. */
  timeZone: string | null;
  catchUp: 'once' | 'skip' | null;
  holdHours: number | null;
  capUsd: number | null;
  runner: string | null;
  folder: string | null;
  nextDue: string | null;
  lastRun: Run | null;
  waitingApprovals: number;
  missed: boolean;
}

/** What to write in a task's file; what is left out stays as it is. */
export interface TaskChange {
  name?: string;
  title?: string;
  prompt?: string;
  agent?: string;
  cron?: string;
  at?: string;
  timeZone?: string;
  catchUp?: 'once' | 'skip';
  holdHours?: number;
  capUsd?: number;
  runner?: string;
  folder?: string;
  /** Fields to take out, by the names the file gives them. */
  unset?: string[];
  released?: boolean;
}

export interface Tasks {
  items: Task[];
  problems: { name: string; reason: string }[];
}

/** A change Enkidu thought of, waiting for the user's answer or answered. */
export interface Suggestion {
  id: string;
  kind: string;
  action: string;
  target: string | null;
  subject: string;
  reason: string;
  status: 'waiting' | 'applied' | 'rejected';
  space: string | null;
  conversationId: string | null;
  conversationTitle: string | null;
  text: string | null;
  match: string | null;
  description: string | null;
  /** What it would do to the files as they are now. */
  diff: string | null;
  /** Why it cannot be applied now. */
  problem: string | null;
  /** Stands for the diff, and is sent to approve it. */
  shown: string | null;
  note: string | null;
}

/** A change made to memory, knowledge, skills, agents or spaces. */
export interface LoggedChange {
  id: string;
  kind: string;
  summary: string;
  createdAt: string;
  space: string | null;
  conversationId: string | null;
  conversationTitle: string | null;
  agentId: string | null;
  /** The change this one took back. */
  undoesId: string | null;
  undoneAt: string | null;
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

async function ask<T>(method: string, path: string, body?: unknown): Promise<T> {
  return (await read(
    await fetch(path, {
      method,
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    }),
  )) as T;
}

export const computer = () => get<{ name: string | null }>('/auth/device');

export const post = <T = unknown>(path: string, body?: unknown) => ask<T>('POST', path, body);

/** A page of the chats of the list, or of the archived ones; with words, of those that say them. */
export function conversations(query = '', archived = false, before?: string, spaceId?: string): Promise<Page> {
  const asked = new URLSearchParams();
  if (spaceId) {
    asked.set('spaceId', spaceId);
  }

  if (query) {
    asked.set('query', query);
  }

  if (archived) {
    asked.set('archived', 'only');
  }

  if (before) {
    asked.set('before', before);
  }

  return get<Page>(`/v1/conversations${asked.size ? `?${asked}` : ''}`);
}

/** What to change of a chat; an empty model or level goes back to the default. */
export interface Change {
  title?: string;
  archived?: boolean;
  model?: string;
  reasoning?: string;
}

export const change = (id: string, asked: Change) => ask<Conversation>('PATCH', chat(id), asked);

export const removeChat = (id: string) => ask<void>('DELETE', chat(id));

export const exportUrl = (id: string) => `${chat(id)}/export`;

export interface Compacted {
  compacted: boolean;
  turns: number;
  tokensBefore: number;
  tokensAfter: number;
}

export const compact = (id: string) => post<Compacted>(`${chat(id)}/compact`);

export const models = () => get<Models>('/v1/models');

interface Described {
  name: string;
  description: string;
  /** The space it belongs to; null for one that works everywhere. */
  space: string | null;
}

export interface SkillsThere {
  items: Described[];
  problems: { folder: string; reason: string }[];
}

export interface ToolsThere {
  /** trust is trusted, new or changed: a call asks first unless it is trusted. */
  /** update is the folder of an update Enkidu wrote for the tool. */
  items: (Described & { trust: string; secrets: string[]; update: string | null })[];
  problems: { folder: string; reason: string }[];
}

export interface ServersThere {
  items: (Described & { kind: string; state: string; tools: number | null; error: string | null })[];
  problems: { source: string; reason: string }[];
}

const there = <T>(what: 'skills' | 'tools' | 'mcp', spaceId: string | null) =>
  get<T>(`/v1/${what}${spaceId ? `?spaceId=${spaceId}` : ''}`);

export interface SecretState {
  name: string;
  set: boolean;
}

export type SignInState = 'none' | 'connected' | 'ended';

export interface ServerDetails {
  entry: ServerEntry;
  secrets: SecretState[];
  /** Null for a server that cannot be signed in to: a program, or one given a key. */
  signIn: SignInState | null;
}

const server = (name: string, space: string | null, more = '') => `/v1/mcp/${encodeURIComponent(name)}${more}${placeQuery(space)}`;

export const serverDetails = (name: string, space: string | null) => get<ServerDetails>(server(name, space));

export const saveServer = (
  name: string,
  space: string | null,
  body: { entry: ServerEntry; secrets: Record<string, string>; create: boolean },
) => ask<ServerDetails>('PUT', server(name, space), body);

export const removeServer = (name: string, space: string | null) => ask('DELETE', server(name, space));

export const tryServer = (name: string, space: string | null) =>
  post<{ tools: string[]; error: string | null }>(server(name, space, '/try'));

/** Begins signing in, and gives the other service's page to do it on. */
export const signInToServer = (name: string, space: string | null) => post<{ url: string }>(server(name, space, '/sign-in'));

export const signOutOfServer = (name: string, space: string | null) => ask('DELETE', server(name, space, '/sign-in'));

export interface Account {
  name: string;
  space: string | null;
  /** The host the server is at. */
  address: string;
  state: SignInState;
}

export const accounts = async () => (await get<{ items: Account[] }>('/v1/accounts')).items;

export interface AccountService {
  id: string;
  title: string;
  on: boolean;
  granted: boolean;
  used: string | null;
}

export interface GoogleAccount {
  state: SignInState;
  who: string | null;
  clientId: string | null;
  /** The address to give the client in Google's console. */
  returnAddress: string | null;
  services: AccountService[];
}

export const googleAccount = () => get<GoogleAccount>('/v1/accounts/google');

/** Begins signing in, and gives Google's page to do it on. The client is left out to sign in with the one stored. */
export const signInToGoogle = (services: string[], client?: { clientId: string; clientSecret: string }) =>
  post<{ url: string }>('/v1/accounts/google/sign-in', { ...client, services });

export const switchGoogle = (services: string[]) => ask<GoogleAccount>('PUT', '/v1/accounts/google/services', { services });

export const disconnectGoogle = () => ask('DELETE', '/v1/accounts/google');

/** A code that waits to be typed on Microsoft's page. */
export interface MicrosoftCode {
  code: string;
  url: string;
  until: string;
}

export interface MicrosoftAccount {
  state: SignInState;
  who: string | null;
  clientId: string | null;
  waiting: MicrosoftCode | null;
  /** Why the last sign-in did not complete. */
  failed: string | null;
  services: AccountService[];
}

export const microsoftAccount = () => get<MicrosoftAccount>('/v1/accounts/microsoft');

/** Begins signing in, and gives the code to type. The application's ID is left out to sign in with the one stored. */
export const signInToMicrosoft = (services: string[], clientId?: string) =>
  post<MicrosoftCode>('/v1/accounts/microsoft/sign-in', { clientId, services });

export const switchMicrosoft = (services: string[]) => ask<MicrosoftAccount>('PUT', '/v1/accounts/microsoft/services', { services });

export const disconnectMicrosoft = () => ask('DELETE', '/v1/accounts/microsoft');

export interface ToolForm {
  description: string;
  command: string[];
  parameters: unknown;
  secrets: string[];
  timeoutSeconds: number;
  network: boolean;
}

export interface ToolFile {
  path: string;
  /** Null for a file that is not text, or too long to read on a screen. */
  text: string | null;
  bytes: number;
}

export interface ToolDetails {
  name: string;
  form: ToolForm | null;
  problem: string | null;
  /** Null for a folder that is not yet a tool. */
  trust: string | null;
  secrets: SecretState[];
  files: ToolFile[];
  fingerprint: string | null;
  /** For a folder that updates a tool, what it would change. */
  update: ToolUpdate | null;
  /** For a tool, the folder of an update that is ready for it. */
  draft: string | null;
}

export interface ToolUpdate {
  space: string | null;
  /** The fingerprint of the installed folder the differences were taken against. */
  replaces: string;
  /** diff is null for a file that cannot be shown as text. */
  files: { path: string; diff: string | null }[];
  wider: string[];
  why: string | null;
  /** Updating counts as approving the new version. */
  approves: boolean;
}

export interface ToolDraftInfo {
  folder: string;
  name: string;
  description: string;
  problem: string | null;
}

const tool = (name: string, space: string | null) => `/v1/tools/${encodeURIComponent(name)}${placeQuery(space)}`;

export const toolDetails = (name: string, space: string | null) => get<ToolDetails>(tool(name, space));

export const saveTool = (
  name: string,
  space: string | null,
  body: { form: ToolForm; scriptFile: string | null; scriptText: string | null; secrets: Record<string, string>; create: boolean },
) => ask<ToolDetails>('PUT', tool(name, space), body);

export const removeTool = (name: string, space: string | null) => ask('DELETE', tool(name, space));

export const toolDrafts = () => get<{ items: ToolDraftInfo[] }>('/v1/tool-drafts');
export const removeDraft = (folder: string) => ask('DELETE', `/v1/tool-drafts?${new URLSearchParams({ folder })}`);

export const draftDetails = (folder: string) => get<ToolDetails>(`/v1/tool-drafts/files?${new URLSearchParams({ folder })}`);

export const installTool = (body: {
  folder: string;
  fingerprint: string;
  space: string | null;
  secrets: Record<string, string>;
  replace: boolean;
  replaces?: string;
}) => post<ToolDetails>('/v1/tool-drafts/install', body);

export const inventory = (spaceId: string | null) =>
  Promise.all([there<SkillsThere>('skills', spaceId), there<ToolsThere>('tools', spaceId), there<ServersThere>('mcp', spaceId)]);

export interface Doc {
  /** Without .md, such as career/cv. */
  path: string;
  description: string;
  /** yyyy-MM-dd; empty when the file does not say. */
  updated: string;
  oversized: boolean;
  space: string | null;
}

export interface Knowledge {
  items: Doc[];
  problems: { path: string; reason: string }[];
}

export interface DocumentChange {
  description?: string;
  text?: string;
  to?: string;
}

const inSpace = (spaceId: string | null) => (spaceId ? `?spaceId=${spaceId}` : '');

// A part that is a dot or two would be taken by the browser for another address.
function documentAt(path: string, spaceId: string | null): string {
  const parts = path.split('/');
  if (parts.some(part => part === '' || part === '.' || part === '..')) {
    throw new Refusal('A path is folders and a document, such as career/cv.');
  }

  return `/v1/knowledge/${parts.map(encodeURIComponent).join('/')}${inSpace(spaceId)}`;
}

export const knowledge = (spaceId: string | null) => get<Knowledge>(`/v1/knowledge${inSpace(spaceId)}`);

export const documentOf = async (path: string, spaceId: string | null) =>
  get<{ info: Doc; text: string }>(documentAt(path, spaceId));

export const writeDocument = async (method: 'POST' | 'PATCH' | 'DELETE', path: string, spaceId: string | null, asked?: DocumentChange) =>
  ask<{ message: string }>(method, documentAt(path, spaceId), asked);

export const setUpLibrarian = (spaceId: string | null) => post<{ message: string }>(`/v1/knowledge-librarian${inSpace(spaceId)}`);

/** A file an agent made, or that was put in a files folder. */
export interface AgentFile {
  id: string;
  name: string;
  sizeBytes: number;
  state: string;
  /** Relative to the home folder on the server. */
  path: string;
  description: string | null;
  updatedAt: string;
  spaceId: string | null;
  conversationId: string | null;
  conversationTitle: string | null;
  taskId: string | null;
  task: string | null;
}

/** A page of the files of a state. Where is empty for all, none for those in no space, tasks for those a task made, or a space's id. */
export const filesIn = (state: string, where: string, before?: string) =>
  get<PageOf<AgentFile>>(
    `/v1/files?${paged({ state, ...(where === 'none' ? { noSpace: 'true' } : where === 'tasks' ? { byTask: 'true' } : { spaceId: where }) }, before)}`,
  );

/** The query for a page of a list. What is empty is left out. */
function paged(asked: Record<string, string>, before?: string, limit = 50): string {
  const all = { ...asked, limit: String(limit), before: before ?? '' };
  return new URLSearchParams(Object.entries(all).filter(([, value]) => value)).toString();
}

/** What was made in a chat, and what the user sent to it, of the files that are still there. */
export async function filesOfChat(id: string): Promise<{ made: AgentFile[]; sent: AgentFile[] }> {
  const [made, sent] = await Promise.all(
    ['conversationId', 'sentTo'].map(async by => (await get<{ items: AgentFile[] }>(`/v1/files?state=present&${by}=${id}`)).items),
  );
  // One that was sent and then changed here is the chat's own work.
  return { made: made!, sent: sent!.filter(file => !made!.some(other => other.id === file.id)) };
}

export const fileOf = (id: string) => get<AgentFile>(`/v1/files/${id}`);

export const changeFile = (id: string, asked: { path?: string; description?: string }) => ask<AgentFile>('PATCH', `/v1/files/${id}`, asked);

export const removeFile = (id: string) => ask<AgentFile>('DELETE', `/v1/files/${id}`);

export interface Provider {
  name: string;
  /** The name of its key; null for a provider that needs none. */
  keyName: string | null;
  keySource: 'file' | 'environment' | null;
  untried: boolean;
}

export const providers = async () => (await get<{ items: Provider[] }>('/v1/providers')).items;

const keyOf = (provider: string) => `/v1/providers/${encodeURIComponent(provider)}/key`;

export const setKey = (provider: string, key: string) => ask<Provider>('PUT', keyOf(provider), { key });

export const removeKey = (provider: string) => ask<Provider>('DELETE', keyOf(provider));

/** A sign-in the vault holds, without its password, which is never sent. */
export interface VaultEntry {
  name: string;
  site: string;
  username: string;
}

export const vaultEntries = async () => (await get<{ items: VaultEntry[] }>('/v1/vault')).items;

const entryAt = (name: string) => `/v1/vault/${encodeURIComponent(name)}`;

export const storeEntry = ({ name, ...asked }: VaultEntry & { password: string }) => ask<VaultEntry>('PUT', entryAt(name), asked);

export const removeEntry = (name: string) => ask<void>('DELETE', entryAt(name));

export interface TelegramStatus {
  configured: boolean;
  source: 'file' | 'environment' | null;
  bot: string | null;
  paired: boolean;
  pairing: { code: string; expiresAt: string } | null;
  problem: string | null;
}

export const telegram = () => get<TelegramStatus>('/v1/telegram');

export const setToken = (token: string) => ask<TelegramStatus>('PUT', '/v1/telegram/token', { token });

export const pairTelegram = () => post<TelegramStatus>('/v1/telegram/pairing');

export const turnTelegramOff = () => ask<TelegramStatus>('DELETE', '/v1/telegram');

/** The bot that only sends, and what it sends. */
export interface TelegramNotifyStatus extends TelegramStatus {
  whenAsked: boolean;
  reports: boolean;
  approvals: boolean;
}

export const telegramNotify = () => get<TelegramNotifyStatus>('/v1/telegram/notifications');

export const setNotifyToken = (token: string) => ask<TelegramNotifyStatus>('PUT', '/v1/telegram/notifications/token', { token });

export const pairNotify = () => post<TelegramNotifyStatus>('/v1/telegram/notifications/pairing');

export const chooseNotify = (chosen: { whenAsked?: boolean; reports?: boolean; approvals?: boolean }) =>
  ask<TelegramNotifyStatus>('PATCH', '/v1/telegram/notifications', chosen);

export const testNotify = () => post<TelegramNotifyStatus>('/v1/telegram/notifications/test');

export const turnNotifyOff = () => ask<TelegramNotifyStatus>('DELETE', '/v1/telegram/notifications');

export interface UsageGroup {
  key: string;
  /** An agent's name or a chat's title, where it is still known. */
  label: string | null;
  calls: number;
  inputTokens: number;
  outputTokens: number;
  cachedTokens: number;
  costUsd: number | null;
  unpricedCalls: number;
}

export interface Usage {
  from: string;
  to: string;
  groups: UsageGroup[];
  total: UsageGroup;
}

/** What was spent, grouped by day, agent, model, chat or purpose; the last 30 days when no first day is given. */
export const usage = (by: string, from: string | null) => get<Usage>(`/v1/usage?${new URLSearchParams(from ? { by, from } : { by })}`);

/** The address the web app is served at. */
export const webAddress = async () => (await get<{ url: string | null }>('/v1/web')).url;

export const setTimeZone = (timeZone: string | null) => ask<{ id: string; set: boolean }>('PUT', '/v1/timezone', { timeZone });

export interface ModelSettings {
  defaultModel: string;
  cheapModel: string;
  imageModel: string;
  speechModel: string;
  tidiesSpeech: boolean;
  /** 'off' or 'default' for every model; null when neither is set. */
  reasoning: string | null;
  builtInModel: string;
}

export type ModelChange = Partial<{
  defaultModel: string;
  cheapModel: string;
  imageModel: string;
  speechModel: string;
  tidiesSpeech: boolean;
  reasoning: string;
}>;

export const modelSettings = () => get<ModelSettings>('/v1/settings/models');

export const changeModelSettings = (change: ModelChange) => ask<ModelSettings>('PATCH', '/v1/settings/models', change);

export interface ServiceSettings {
  dailyCapUsd: number | null;
  chatFolder: string | null;
  standardChatFolder: string;
  port: number;
}

/** What can do tasks in place of Enkidu's own agents. */
export interface Runner {
  name: string;
  title: string;
}

export interface Extension {
  name: string;
  /** The Enkidu version it was built for; null when that could not be read. */
  version: string | null;
  /** Why it is not loaded; null when it is. */
  problem: string | null;
  lines: { label: string; value: string }[];
}

export const extensions = () => get<{ items: Extension[]; runners: Runner[] }>('/v1/extensions');

export const serviceSettings = () => get<ServiceSettings>('/v1/settings');

export const setDailyCap = (usd: number | null) => ask<ServiceSettings>('PUT', '/v1/settings/daily-cap', { usd });

export const setChatFolder = (path: string | null) => ask<ServiceSettings>('PUT', '/v1/settings/chat-folder', { path });

export interface MemoryFile {
  target: string;
  space: string | null;
  agent: string | null;
  characters: number;
}

export interface MemoryText {
  text: string;
  limit: number;
}

export interface PermissionRule {
  tool: string;
  /** The rule of the file shown; null in a space's or an agent's that says nothing of the tool. */
  rule: string | null;
  everywhere: string;
}

/** `place` is the query that names a space or an agent, or nothing for the rules everywhere. */
export const permissions = (place: string) => get<{ items: PermissionRule[] }>(`/v1/permissions?${place}`);

export const setPermission = (place: string, tool: string, rule: string | null) =>
  ask<{ items: PermissionRule[] }>('PUT', `/v1/permissions?${place}`, { tool, rule });

export const memoryFiles = () => get<{ items: MemoryFile[] }>('/v1/memory');

/** `query` names the file, as `memoryQuery` writes it. */
export const memoryText = (query: string) => get<MemoryText>(`/v1/memory/file?${query}`);

export const saveMemory = (query: string, text: string, was: string) =>
  ask<MemoryText>('PUT', `/v1/memory/file?${query}`, { text, was });

export const backupUrl = '/v1/backup';

export const skillsOf = async (spaceId: string | null) =>
  (await get<{ items: Skill[] }>(`/v1/skills${spaceId ? `?spaceId=${spaceId}` : ''}`)).items;

/** A chat with what was said in its newest turns, or in those before one. */
export const conversation = (id: string, turns: number, before?: string) =>
  get<Detail>(`${chat(id)}?turns=${turns}${before ? `&before=${before}` : ''}`);

const task = (name: string) => `/v1/tasks/${encodeURIComponent(name)}`;

export const makeTask = (asked: TaskChange) => post('/v1/tasks', asked);

export const changeTask = (name: string, asked: TaskChange) => ask('PATCH', task(name), asked);

export const removeTask = (name: string) => ask('DELETE', task(name));

export const actOnTask = (name: string, action: 'release' | 'hold' | 'run') => post<{ message: string }>(`${task(name)}/${action}`);

export const releaseAll = () => post<{ message: string }>('/v1/tasks/release-all');

export const taskRuns = (name: string, before?: string, limit?: number) => get<PageOf<Run>>(`${task(name)}/runs?${paged({}, before, limit)}`);

export const suggestions = async (status: 'waiting' | 'rejected' = 'waiting') =>
  (await get<{ items: Suggestion[] }>(`/v1/suggestions?status=${status}`)).items;

export const editSuggestion = (id: string, asked: { text?: string; description?: string }) =>
  ask<Suggestion>('PATCH', `/v1/suggestions/${id}`, asked);

export const approveSuggestion = (id: string, shown: string) => post<{ message: string }>(`/v1/suggestions/${id}/approve`, { shown });

export const rejectSuggestion = (id: string, note: string) =>
  post<{ message: string }>(`/v1/suggestions/${id}/reject`, { note: note || null });

export const makeReview = (spaceId: string) => post(`/v1/learning-review${spaceId ? `?spaceId=${spaceId}` : ''}`);

export const changes = (kind: string, spaceId: string | null, before?: string) =>
  get<PageOf<LoggedChange>>(`/v1/changes?${paged({ kind, spaceId: spaceId ?? '' }, before)}`);

export type RemovedKind = 'file' | 'task' | 'tool' | 'knowledge' | 'agent' | 'skill' | 'space' | 'other';

export interface RemovedEntry {
  /** Where it is now, relative to the home folder on the server. */
  path: string;
  kind: RemovedKind;
  name: string;
  removedAt: string;
  sizeBytes: number;
  space: string | null;
  canRestore: boolean;
  /** Something else stands where it was. */
  taken: boolean;
  /** Where it goes back to was read from its name, as nothing recorded it. */
  guessed: boolean;
  /** A folder a tool was written in, and not an installed tool. */
  draft?: boolean;
}

export const removedThings = async () => (await get<{ items: RemovedEntry[] }>('/v1/removed')).items;

export const removedText = async (path: string) =>
  (await get<{ text: string | null }>(`/v1/removed/preview?${new URLSearchParams({ path })}`)).text;

export const restoreRemoved = (path: string) => post<{ message: string }>('/v1/removed/restore', { path });

export const deleteRemoved = (path: string) => ask<{ message: string }>('DELETE', `/v1/removed?${new URLSearchParams({ path })}`);

export const deleteAllRemoved = (paths: string[]) => post<{ message: string }>('/v1/removed/delete', { paths });

export const changeText = (id: string) => get<{ change: LoggedChange; diff: string }>(`/v1/changes/${id}`);

export const undoChange = (id: string) => post<{ message: string }>(`/v1/changes/${id}/undo`);

export const create = (spaceId: string | null, agentId: string | null) =>
  post<{ id: string }>('/v1/conversations', { spaceId, agentId });

export const send = (id: string, content: string, images?: { mediaType: string; data: string }[], imageModel?: string) =>
  post(`${chat(id)}/messages`, { content, images, imageModel });

/** The models that do one job, such as making pictures, and the one set for it. */
export interface NamedModels {
  items: NamedModel[];
  default: string;
}

export interface NamedModel {
  id: string;
  name: string;
  /** What it costs, in words; null when that is not known. */
  price?: string | null;
}

/** The models that make pictures; none while none can be made. */
export const imageModels = () => get<NamedModels>('/v1/image-models');

/** The models that write out speech; none while nothing can be. */
export const speechModels = () => get<NamedModels>('/v1/speech-models');

/** The words of a recording. Neither it nor they are kept. */
export async function writeOut(recording: Blob, conversationId?: string): Promise<string> {
  const query = conversationId ? `?conversationId=${conversationId}` : '';
  const response = await fetch(`/v1/speech${query}`, { method: 'POST', body: recording });
  return ((await read(response)) as { text: string }).text;
}

/** Keeps a file in the chat's folder, and gives the line a message carries to say where it is. */
export async function upload(id: string, file: File): Promise<string> {
  const response = await fetch(`${chat(id)}/files?name=${encodeURIComponent(file.name)}`, { method: 'POST', body: file });
  return ((await read(response)) as { note: string }).note;
}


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

export const spaces = async () => (await get<{ items: Space[] }>('/v1/spaces')).items;

export const teamList = <T>(kind: Kind) => get<Listed<T>>(`/v1/${kind}`);

const definition = (kind: Kind, name: string) => `/v1/${kind}/${encodeURIComponent(name)}`;

export const definitionOf = (kind: Kind, name: string) => get<Definition>(definition(kind, name));

export const makeDefinition = (kind: Kind, asked: Definition) => post<{ message: string }>(`/v1/${kind}`, asked);

export const changeDefinition = (kind: Kind, name: string, asked: Definition) =>
  ask<{ message: string }>('PATCH', definition(kind, name), asked);

export const removeDefinition = (kind: Kind, name: string) => ask<{ message: string }>('DELETE', definition(kind, name));

/** The newest chats of a space. */
export const chatsOf = (spaceId: string, limit: number) => get<Page>(`/v1/conversations?${paged({ spaceId }, undefined, limit)}`);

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

  const problem = (await response.json().catch(() => null)) as { detail?: string; code?: string } | null;
  throw new Refusal(problem?.detail ?? `Enkidu answered ${response.status}.`, problem?.code);
}
