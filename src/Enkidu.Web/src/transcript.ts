import type { ApprovalRequest, Detail, Image } from './api';
import { sentIn, type Sent } from './files';

/** What a chat shows, in order. */
export type Item = { key: string; turnId: string } & (
  | { kind: 'user'; id: string; text: string; images: Image[] }
  | { kind: 'reply'; id: string; text: string }
  | { kind: 'tool'; id: string; name: string; args: string; state: 'running' | 'done' | 'failed'; result?: string; why?: string; files?: Sent[] }
  | { kind: 'approval'; request: ApprovalRequest }
  | { kind: 'note'; text: string; bad?: boolean }
);

export interface Transcript {
  items: Item[];
  /** The number of the newest event that is in the items. */
  seq: number;
  /** The turns that are waiting or running, oldest first. */
  turns: string[];
}

export interface ChatEvent {
  seq: number;
  type: string;
  // The shape depends on the type, as the service's contracts say.
  data: any;
}

export const eventTypes = [
  'message.created',
  'turn.queued',
  'turn.started',
  'message.delta',
  'message.completed',
  'tool.started',
  'approval.requested',
  'approval.resolved',
  'tool.completed',
  'turn.completed',
  'context.compacted',
  'handoff.started',
  'suggestion.created',
];

const unfinished = 'it did not finish';

// Only a tool that sends is read, since another's result could hold such a line from a file or a page.
const sends = ['send_file', 'create_image', 'delegate', 'spawn'];

// Left out when there are none, as for nearly every call.
const filesIn = (name: string, result: string) => {
  const files = sends.includes(name) ? sentIn(result) : [];
  return files.length > 0 ? files : undefined;
};

/** The chat as it is stored. The turn being answered is left to its events, which follow from `seq`. */
export function fromDetail(detail: Detail): Transcript {
  const active = detail.active?.turnId;
  const items: Item[] = [];
  // A turn's results come in the order of its calls. One that was stopped may have calls with none.
  const unanswered: Extract<Item, { kind: 'tool' }>[] = [];
  for (const message of detail.messages) {
    const { id, turnId } = message;
    if (turnId === active && message.role !== 'user') {
      continue;
    }

    if (message.role === 'user') {
      items.push({ key: id, turnId, kind: 'user', id, text: message.content, images: message.images ?? [] });
    } else if (message.role === 'assistant') {
      if (message.content) {
        items.push({ key: id, turnId, kind: 'reply', id, text: message.content });
      }

      for (const [index, call] of (message.toolCalls ?? []).entries()) {
        const tool = { key: `${id}-${index}`, turnId, kind: 'tool', id: call.id, name: call.name, args: call.arguments, state: 'done' } as const;
        items.push({ ...tool });
        unanswered.push(items.at(-1) as Extract<Item, { kind: 'tool' }>);
      }
    } else {
      const at = unanswered.findIndex(one => one.turnId === turnId);
      const call = at < 0 ? undefined : unanswered.splice(at, 1)[0];
      if (call && message.failed) {
        call.state = 'failed';
        call.why = firstLine(message.content);
      }

      if (call) {
        call.result = message.content;
        call.files = filesIn(call.name, message.content);
      }
    }
  }

  for (const call of unanswered) {
    call.state = 'failed';
    call.why = unfinished;
  }

  return { items, seq: detail.active?.followAfter ?? detail.lastEventSeq, turns: active ? [active] : [] };
}

/** The chat after an event. One that was already taken, as after a reconnection, changes nothing. */
export function apply(before: Transcript, event: ChatEvent): Transcript {
  if (event.seq <= before.seq) {
    return before;
  }

  const data = event.data;
  const turnId: string = data.turnId ?? '';
  const after = { ...before, seq: event.seq };
  const key = `e${event.seq}`;
  switch (event.type) {
    case 'message.created':
      return data.role !== 'user' || after.items.some(item => item.kind === 'user' && item.id === data.messageId)
        ? after
        : {
            ...after,
            items: [
              ...after.items,
              { key: data.messageId, turnId, kind: 'user', id: data.messageId, text: data.content, images: data.images ?? [] },
            ],
          };

    case 'turn.queued':
    case 'turn.started':
      return after.turns.includes(turnId) ? after : { ...after, turns: [...after.turns, turnId] };

    case 'message.delta':
      return reply(after, turnId, data.messageId, written => written + data.text);

    case 'message.completed':
      return reply(after, turnId, data.messageId, () => data.content);

    case 'tool.started':
      return insert(after, { key, turnId, kind: 'tool', id: data.callId, name: data.name, args: data.arguments, state: 'running' });

    case 'tool.completed':
      return {
        ...after,
        items: after.items.map(item =>
          item.kind === 'tool' && item.turnId === turnId && item.id === data.callId && item.state === 'running'
            ? {
                ...item,
                state: data.failed ? 'failed' : 'done',
                result: data.content,
                why: data.failed ? firstLine(data.content) : undefined,
                files: filesIn(item.name, data.content),
              }
            : item,
        ),
      };

    case 'approval.requested':
      return insert(after, { key: data.approvalId, turnId, kind: 'approval', request: data });

    case 'approval.resolved':
      return { ...after, items: after.items.filter(item => item.kind !== 'approval' || item.request.approvalId !== data.approvalId) };

    case 'turn.completed': {
      const ended: Transcript = {
        ...after,
        turns: after.turns.filter(turn => turn !== turnId),
        items: after.items
          .filter(item => item.kind !== 'approval' || item.turnId !== turnId)
          .map(item =>
            item.kind === 'tool' && item.turnId === turnId && item.state === 'running'
              ? { ...item, state: 'failed', why: unfinished }
              : item,
          ),
      };
      if (data.status === 'failed') {
        const why = data.error?.message ?? 'The service log has the details.';
        return insert(ended, { key, turnId, kind: 'note', text: `The reply failed. ${why}`, bad: true });
      }

      return data.status === 'interrupted' ? insert(ended, { key, turnId, kind: 'note', text: 'The reply was stopped.' }) : ended;
    }

    case 'handoff.started': {
      const who = data.kind === 'subagent' ? 'A sub-agent' : data.agent;
      return insert(after, { key, turnId, kind: 'note', text: `${who} is working on it` });
    }

    case 'context.compacted':
      // One asked for by hand belongs to no reply.
      return data.turnId
        ? insert(after, { key, turnId, kind: 'note', text: 'Earlier messages were summarized to make room.' })
        : after;

    case 'suggestion.created':
      return insert(after, { key, turnId, kind: 'note', text: `Suggested: ${data.subject}` });

    default:
      return after;
  }
}

/** Sets the text of the reply being written, which starts it when it is not there. */
function reply(chat: Transcript, turnId: string, id: string, text: (written: string) => string): Transcript {
  const found = chat.items.find(item => item.kind === 'reply' && item.id === id);
  const written = text(found?.kind === 'reply' ? found.text : '');
  if (!found) {
    return written ? insert(chat, { key: id, turnId, kind: 'reply', id, text: written }) : chat;
  }

  return {
    ...chat,
    items: written ? chat.items.map(item => (item === found ? { ...found, text: written } : item)) : chat.items.filter(item => item !== found),
  };
}

// A message sent while a reply is being written is already there, and what the reply still says belongs before it.
function insert(chat: Transcript, item: Item): Transcript {
  const last = chat.items.findLastIndex(other => other.turnId === item.turnId);
  const at = last < 0 ? chat.items.length : last + 1;
  return { ...chat, items: chat.items.toSpliced(at, 0, item) };
}

function firstLine(text: string): string {
  const line = text.trim().split('\n')[0] ?? '';
  return line.length > 200 ? `${line.slice(0, 199)}…` : line;
}
