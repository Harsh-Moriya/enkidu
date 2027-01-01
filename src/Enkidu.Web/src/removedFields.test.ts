import { describe, expect, it } from 'vitest';
import type { RemovedEntry } from './api';
import { goesBack, kindsAmong, wordOf } from './removedFields';

const entry = (over: Partial<RemovedEntry>): RemovedEntry => ({
  path: 'removed/x',
  kind: 'task',
  name: 'x',
  removedAt: '2026-12-30T10:00:00+00:00',
  sizeBytes: 1,
  space: null,
  canRestore: true,
  taken: false,
  guessed: false,
  ...over,
});

describe('what was removed', () => {
  it('says where each kind goes back to', () => {
    expect(goesBack(entry({}))).toBe('Tasks, on hold');
    expect(goesBack(entry({ kind: 'file', space: 'work' }))).toBe('Files in work');
    expect(goesBack(entry({ kind: 'tool' }))).toBe('Your tools');
    expect(goesBack(entry({ kind: 'knowledge', space: 'work' }))).toBe('Knowledge in work');
    expect(goesBack(entry({ kind: 'space' }))).toBe('Spaces');
    expect(goesBack(entry({ kind: 'tool', draft: true, space: 'work' }))).toBe('The folder it was written in in work');
    expect([wordOf(entry({ kind: 'tool', draft: true })), wordOf(entry({ kind: 'tool' }))]).toEqual(['tool, not installed', 'tool']);
    expect(goesBack(entry({ kind: 'other', canRestore: false }))).toBeNull();
  });

  it('filters by the kinds that are there, in one order', () => {
    expect(kindsAmong([entry({ kind: 'tool' }), entry({ kind: 'file' }), entry({ kind: 'tool' })])).toEqual(['file', 'tool']);
  });
});
