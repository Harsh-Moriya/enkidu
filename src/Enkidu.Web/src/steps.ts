import { activity } from './activity';
import { askUser } from './api';
import type { Item } from './transcript';

export type Call = Extract<Item, { kind: 'tool' }>;

/** What a chat shows, with finished calls that follow one another folded into one. A question to the user stands by itself. */
export type Shown = Item | { key: string; kind: 'steps'; calls: Call[] };

export function folded(items: Item[]): Shown[] {
  const shown: Shown[] = [];
  for (const item of items) {
    const last = shown.at(-1);
    if (item.kind !== 'tool' || item.state === 'running' || item.name === askUser) {
      shown.push(item);
    } else if (last?.kind === 'steps') {
      last.calls.push(item);
    } else if (last?.kind === 'tool' && last.state !== 'running' && last.name !== askUser) {
      shown.splice(-1, 1, { key: `${last.key} on`, kind: 'steps', calls: [last, item] });
    } else {
      shown.push(item);
    }
  }

  return shown;
}

// How several of one kind are counted; what is not here is said once.
const counted: Record<string, (count: number) => string> = {
  read_file: count => `Read ${count} files`,
  write_file: count => `Wrote ${count} files`,
  edit_file: count => `Edited ${count} files`,
  send_file: count => `Sent ${count} files`,
  create_image: count => `Created ${count} images`,
  web_fetch: count => `Read ${count} pages`,
  load_skill: count => `Loaded ${count} skills`,
  use_server: count => `Connected to ${count} servers`,
};

const mostKinds = 3;

/** Several calls in one line, such as "Searched the web and read 2 pages". */
export function wordsOf(calls: Call[]): string {
  const kinds = [...new Set(calls.map(call => call.name))].map(name => {
    const same = calls.filter(call => call.name === name);
    // A file changed twice is one file, while two commands are two whatever they ran.
    const words = [...new Set(same.map(call => activity(name, call.args).done))];
    return name === 'shell' && same.length > 1
      ? `Ran ${same.length} commands`
      : words.length === 1
        ? words[0]!
        : (counted[name]?.(words.length) ?? activity(name, '{}').done);
  });
  const named = kinds.length > mostKinds ? [...kinds.slice(0, mostKinds), `${kinds.length - mostKinds} more`] : kinds;
  const [first, ...rest] = named;
  const later = rest.map(words => words.charAt(0).toLowerCase() + words.slice(1));
  const all = later.length === 0 ? first! : `${[first, ...later.slice(0, -1)].join(', ')} and ${later.at(-1)}`;
  const failed = calls.filter(call => call.state === 'failed').length;
  return failed > 0 ? `${all} · ${failed} failed` : all;
}
