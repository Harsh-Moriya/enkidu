import type { MemoryFile } from './api';

/** What a memory file is called, and what is said of it. */
export function namesOfMemory({ target, space, agent }: Omit<MemoryFile, 'characters'>): { title: string; sub: string } {
  switch (target) {
    case 'user':
      return { title: 'About you', sub: 'USER.md, goes with every message' };
    case 'instructions':
      return { title: 'Instructions', sub: 'ENKIDU.md, for every agent' };
    case 'learning':
      return { title: 'What to learn', sub: 'LEARNING.md, what to take note of' };
    case 'space':
      return { title: space!, sub: 'what is remembered in this space' };
    default:
      return { title: agent!, sub: space ? `what this agent of ${space} remembers` : 'what this agent remembers' };
  }
}

/** The part of an address that names one memory file. */
export function memoryQuery({ target, space, agent }: Omit<MemoryFile, 'characters'>): string {
  const query = new URLSearchParams({ target });
  if (space) {
    query.set('space', space);
  }

  if (agent) {
    query.set('agent', agent);
  }

  return query.toString();
}
