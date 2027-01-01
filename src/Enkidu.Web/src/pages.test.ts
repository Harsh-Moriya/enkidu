import { describe, expect, it } from 'vitest';
import type { Conversation } from './api';
import { edited, extended, joined, refreshed, reread } from './pages';

const chat = (id: string, hour: number, title = id) => ({ id, title, updatedAt: `2026-12-29T${String(hour).padStart(2, '0')}:00:00+00:00` }) as Conversation;
const ids = (listed: { items: Conversation[] }) => listed.items.map(one => one.id);

// Two to a page: e and d were read first, then c and b.
const first = refreshed(null, { items: [chat('e', 5), chat('d', 4)], next: 'after-d' });
const both = extended(first, { items: [chat('c', 3), chat('b', 2)], next: 'after-b' });

describe('a list read in pages', () => {
  it('reads on from where it was read up to', () => {
    expect(ids(both)).toEqual(['e', 'd', 'c', 'b']);
    expect(both.next).toBe('after-b');
  });

  it('keeps what was read beyond the first page when that is read again', () => {
    // A new chat pushes d off the first page, and b is written in and comes to the top.
    const again = refreshed(both, { items: [chat('b', 7), chat('f', 6)], next: 'after-f' });

    expect(ids(again)).toEqual(['b', 'f', 'e', 'd', 'c']);
    expect(again.next).toBe('after-b');
  });

  it('drops one that is gone from where the first page reaches', () => {
    expect(ids(refreshed(both, { items: [chat('e', 5), chat('c', 3)], next: 'after-c' }))).toEqual(['e', 'c', 'b']);
  });

  it('is the first page alone where that holds everything', () => {
    const all = refreshed(both, { items: [chat('e', 5)], next: null });

    expect(ids(all)).toEqual(['e']);
    expect(all.next).toBeNull();
  });

  it('takes a change made from the list, however far down', () => {
    expect(edited(both, 'b', chat('b', 2, 'Renamed')).items.at(-1)?.title).toBe('Renamed');
    expect(ids(edited(both, 'c', null))).toEqual(['e', 'd', 'b']);
  });
});

describe('any other list read in pages', () => {
  const of = (...names: string[]) => names.map(id => ({ id }));
  const named = (listed: { items: { id: string }[] }) => listed.items.map(one => one.id);
  const shown = joined({ items: of('e', 'd'), next: 'after-d', total: 9 }, { items: of('d', 'c', 'b'), next: 'after-b' });

  it('reads on without showing one twice, and keeps the count', () => {
    expect(named(shown)).toEqual(['e', 'd', 'c', 'b']);
    expect([shown.next, shown.total]).toEqual(['after-b', 9]);
  });

  it('keeps what was read beyond the first page when that is read again', () => {
    // f is new, and c was changed and comes to the top.
    const again = reread(shown, { items: of('f', 'c', 'e'), next: 'after-e' });

    expect(named(again)).toEqual(['f', 'c', 'e', 'd', 'b']);
    expect(again.next).toBe('after-b');
  });

  it('starts again where the two cannot be joined, or the first page holds everything', () => {
    expect(reread(shown, { items: of('h', 'g'), next: 'after-g' })).toEqual({ items: of('h', 'g'), next: 'after-g' });
    expect(named(reread(shown, { items: of('e', 'd'), next: null }))).toEqual(['e', 'd']);
  });
});
