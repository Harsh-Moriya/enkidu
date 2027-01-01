import type { RemovedEntry, RemovedKind } from './api';
import type { IconName } from './Icon';

/** How each kind of removed thing is shown: its filter, its word and its icon. */
export const removedKinds: Record<RemovedKind, { filter: string; word: string; icon: IconName }> = {
  file: { filter: 'Files', word: 'file', icon: 'file' },
  task: { filter: 'Tasks', word: 'task', icon: 'clock' },
  tool: { filter: 'Tools', word: 'tool', icon: 'wrench' },
  knowledge: { filter: 'Knowledge', word: 'document', icon: 'book' },
  agent: { filter: 'Agents', word: 'agent', icon: 'users' },
  skill: { filter: 'Skills', word: 'skill', icon: 'bulb' },
  space: { filter: 'Spaces', word: 'space', icon: 'layers' },
  other: { filter: 'Other', word: 'other', icon: 'box' },
};

/** Where one goes back to, in words; null where it cannot be put back. */
export function goesBack(entry: RemovedEntry): string | null {
  if (!entry.canRestore) {
    return null;
  }

  const inSpace = entry.space ? ` in ${entry.space}` : '';
  if (entry.draft) {
    return `The folder it was written in${inSpace}`;
  }

  switch (entry.kind) {
    case 'file':
      return `Files${inSpace}`;
    case 'task':
      return `Tasks${inSpace}, on hold`;
    case 'tool':
      return `Your tools${inSpace}`;
    case 'space':
      return 'Spaces';
    default:
      return `${removedKinds[entry.kind].filter}${inSpace}`;
  }
}

/** What one is, in words. */
export const wordOf = (entry: RemovedEntry) => (entry.draft ? 'tool, not installed' : removedKinds[entry.kind].word);

/** The kinds that are among what was removed, in the order they are filtered by. */
export const kindsAmong = (items: RemovedEntry[]) =>
  (Object.keys(removedKinds) as RemovedKind[]).filter(kind => items.some(entry => entry.kind === kind));
