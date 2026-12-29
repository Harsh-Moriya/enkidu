import { describe, expect, it } from 'vitest';
import type { Detail, Message } from './api';
import { activity } from './activity';
import { apply, fromDetail, type ChatEvent, type Transcript } from './transcript';

const said = (id: string, turnId: string, role: Message['role'], content: string, more: Partial<Message> = {}): Message => ({
  id,
  turnId,
  role,
  content,
  ...more,
});

const stored = (messages: Message[], active: Detail['active'] = null): Detail => ({
  summary: {} as Detail['summary'],
  messages,
  lastEventSeq: 10,
  earlier: false,
  active,
});

const call = (id: string, name: string) => ({ id, name, arguments: '{}' });

/** Each item as its kind and what it says. */
const shown = (chat: Transcript) =>
  chat.items.map(item => {
    switch (item.kind) {
      case 'tool':
        return `tool ${item.name} ${item.state}`;
      case 'approval':
        return `approval ${item.request.summary}`;
      default:
        return `${item.kind} ${item.text}`;
    }
  });

const follow = (chat: Transcript, ...events: [number, string, object][]) =>
  events.reduce((state, [seq, type, data]) => apply(state, { seq, type, data } as ChatEvent), chat);

describe('a chat', () => {
  it('shows a sent file only from a tool that sends', () => {
    const line = '[file: 0123456789abcdef0123456789abcdef, 9 bytes, a.txt]';
    const chat = fromDetail(
      stored([
        said('1', 'a', 'assistant', '', { toolCalls: [call('c1', 'read_file'), call('c2', 'spawn')] }),
        said('2', 'a', 'tool', line),
        said('3', 'a', 'tool', line),
      ]),
    );

    expect(chat.items.map(item => item.kind === 'tool' && item.files?.map(file => file.name))).toEqual([undefined, ['a.txt']]);
  });

  it('shows what is stored, with the calls that failed marked', () => {
    const chat = fromDetail(
      stored([
        said('1', 'a', 'user', 'check the site'),
        said('2', 'a', 'assistant', '', { toolCalls: [call('c1', 'read_file'), call('c2', 'shell')] }),
        said('3', 'a', 'tool', 'the log'),
        said('4', 'a', 'tool', 'not allowed\nmore', { failed: true }),
        said('5', 'a', 'assistant', 'done'),
      ]),
    );

    expect(shown(chat)).toEqual(['user check the site', 'tool read_file done', 'tool shell failed', 'reply done']);
    expect(chat.seq).toBe(10);
    expect(chat.turns).toEqual([]);
  });

  it('does not give a stopped call the result of a later one', () => {
    const chat = fromDetail(
      stored([
        said('1', 'a', 'assistant', '', { toolCalls: [call('c1', 'shell')] }),
        said('2', 'b', 'assistant', '', { toolCalls: [call('c1', 'read_file')] }),
        said('3', 'b', 'tool', 'the log'),
      ]),
    );

    expect(shown(chat)).toEqual(['tool shell failed', 'tool read_file done']);
  });

  it('leaves the turn being answered to its events, and shows nothing twice', () => {
    const detail = stored(
      [said('1', 'a', 'user', 'go'), said('2', 'a', 'assistant', 'looking', { toolCalls: [call('c1', 'shell')] })],
      { turnId: 'a', followAfter: 2 },
    );

    const chat = follow(
      fromDetail(detail),
      [3, 'message.completed', { turnId: 'a', messageId: '2', content: 'looking' }],
      [4, 'tool.started', { turnId: 'a', callId: 'c1', name: 'shell', arguments: '{}' }],
    );

    expect(shown(chat)).toEqual(['user go', 'reply looking', 'tool shell running']);
    expect(chat.turns).toEqual(['a']);
  });

  it('builds a reply from its pieces, and takes each event once', () => {
    const pieces: [number, string, object][] = [
      [11, 'message.created', { turnId: 'a', messageId: '1', role: 'user', content: 'hi' }],
      [12, 'turn.started', { turnId: 'a' }],
      [13, 'message.delta', { turnId: 'a', messageId: '2', text: 'Hel' }],
      [14, 'message.delta', { turnId: 'a', messageId: '2', text: 'lo' }],
    ];
    const once = follow(fromDetail(stored([])), ...pieces);

    const again = follow(once, ...pieces);
    const whole = follow(again, [15, 'message.completed', { turnId: 'a', messageId: '2', content: 'Hello there' }]);

    expect(shown(again)).toEqual(['user hi', 'reply Hello']);
    expect(shown(whole)).toEqual(['user hi', 'reply Hello there']);
  });

  it('keeps a reply before a message that was sent while it was being written', () => {
    const chat = follow(
      fromDetail(stored([said('1', 'a', 'user', 'first')], { turnId: 'a', followAfter: 10 })),
      [11, 'message.created', { turnId: 'b', messageId: '3', role: 'user', content: 'second' }],
      [12, 'turn.queued', { turnId: 'b' }],
      [13, 'message.completed', { turnId: 'a', messageId: '2', content: 'answer' }],
    );

    expect(shown(chat)).toEqual(['user first', 'reply answer', 'user second']);
    expect(chat.turns).toEqual(['a', 'b']);
  });

  it('asks until the question is settled, and says why a turn ended badly', () => {
    const asked = follow(fromDetail(stored([])), [11, 'turn.started', { turnId: 'a' }], [
      12,
      'approval.requested',
      { turnId: 'a', approvalId: 'q', summary: 'run it' },
    ]);

    const answered = follow(asked, [13, 'approval.resolved', { turnId: 'a', approvalId: 'q' }]);
    const failed = follow(asked, [14, 'turn.completed', { turnId: 'a', status: 'failed', error: { message: 'No key.' } }]);
    const stopped = follow(asked, [15, 'turn.completed', { turnId: 'a', status: 'interrupted' }]);

    expect(shown(asked)).toEqual(['approval run it']);
    expect(shown(answered)).toEqual([]);
    expect(shown(failed)).toEqual(['note The reply failed. No key.']);
    expect(shown(stopped)).toEqual(['note The reply was stopped.']);
    expect(failed.turns).toEqual([]);
  });
});

describe('what a tool gave back', () => {
  it('is kept, whether it was stored or is followed', () => {
    const chat = follow(
      fromDetail(
        stored([said('1', 'a', 'assistant', '', { toolCalls: [call('c1', 'shell')] }), said('2', 'a', 'tool', 'Exit code 0\n81% full')]),
      ),
      [11, 'tool.started', { turnId: 'b', callId: 'c2', name: 'read_file', arguments: '{}' }],
      [12, 'tool.completed', { turnId: 'b', callId: 'c2', content: 'the log', failed: false }],
    );

    expect(chat.items.map(item => item.kind === 'tool' && item.result)).toEqual(['Exit code 0\n81% full', 'the log']);
  });
});

describe('a tool call', () => {
  it.each([
    ['read_file', '{"path":"/srv/site/notes.txt"}', 'Read notes.txt'],
    ['web_fetch', '{"url":"https://example.com/a/b"}', 'Read example.com'],
    ['shell', 'not json', 'Ran a command'],
    ['my_tool', '{}', 'Used my tool'],
  ])('is said in words: %s %s', (name, args, done) => expect(activity(name, args).done).toBe(done));
});
