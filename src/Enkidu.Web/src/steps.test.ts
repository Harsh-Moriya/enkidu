import { describe, expect, it } from 'vitest';
import { folded, wordsOf, type Call } from './steps';

let calls = 0;
const call = (name: string, args: object = {}, state: Call['state'] = 'done'): Call => {
  const key = `c${++calls}`;
  return { key, turnId: 't', kind: 'tool', id: key, name, args: JSON.stringify(args), state };
};

describe('steps', () => {
  it('folds finished calls that follow one another, and leaves one alone or running as it is', () => {
    const reply = { key: 'r', turnId: 't', kind: 'reply', id: 'r', text: 'Here.' } as const;
    const items = [call('shell'), call('web_fetch'), call('memory', {}, 'failed'), reply, call('shell'), reply, call('shell'), call('shell', {}, 'running')];

    expect(folded(items).map(one => (one.kind === 'steps' ? one.calls.length : one.kind))).toEqual([3, 'reply', 'tool', 'reply', 'tool', 'tool']);
  });

  it('leaves a question to the user out of them', () => {
    const items = [call('shell'), call('ask_user'), call('shell'), call('web_fetch')];

    expect(folded(items).map(one => (one.kind === 'tool' ? one.name : one.kind))).toEqual(['shell', 'ask_user', 'steps']);
  });

  it.each([
    [[call('web_search', { query: 'a' }), call('web_search', { query: 'b' }), call('web_fetch', { url: 'https://a.com/1' }), call('web_fetch', { url: 'https://b.com' })], 'Searched the web and read 2 pages'],
    [[call('shell'), call('shell'), call('edit_file', { path: 'a/x.ts' }), call('edit_file', { path: 'a/x.ts' })], 'Ran 2 commands and edited x.ts'],
    [[call('shell'), call('memory', {}, 'failed')], 'Ran a command and updated memory · 1 failed'],
    [[call('shell'), call('memory'), call('read_chats'), call('manage'), call('spawn')], 'Ran a command, updated memory, read earlier chats and 2 more'],
  ])('are said in one line', (made, words) => expect(wordsOf(made)).toBe(words));
});
