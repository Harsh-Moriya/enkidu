import type { Conversation } from './api';

/** One answer of a list: some of it, and where to read on from if there are more. */
export interface PageOf<T> {
  items: T[];
  next: string | null;
  /** How many there are in all, where the list says so. */
  total?: number | null;
}

export type Page = PageOf<Conversation>;

/** What has been read of the list. `deeper` once a page beyond the first is in it. */
export interface Listed extends Page {
  deeper: boolean;
}

/** The list after its first page was read again, which leaves what was read beyond that page. */
export function refreshed(shown: Listed | null, first: Page): Listed {
  const last = first.items.at(-1);
  if (!shown || !last || first.next === null) {
    return { ...first, deeper: false };
  }

  const fresh = new Set(first.items.map(chat => chat.id));
  // One that should be on the first page and is not there was deleted or put away.
  const older = shown.items.filter(chat => !fresh.has(chat.id) && chat.updatedAt < last.updatedAt);
  return { items: [...first.items, ...older], next: shown.deeper ? shown.next : first.next, deeper: shown.deeper };
}

/** The list with the page after it. */
export function extended(shown: Listed, page: Page): Listed {
  const known = new Set(shown.items.map(chat => chat.id));
  return { items: [...shown.items, ...page.items.filter(chat => !known.has(chat.id))], next: page.next, deeper: true };
}

/** The list after a change made from it: a chat as it is now, or without it. */
export const edited = (shown: Listed, id: string, now: Conversation | null): Listed => ({
  ...shown,
  items: shown.items.flatMap(chat => (chat.id !== id ? [chat] : now ? [{ ...now, snippet: chat.snippet }] : [])),
});

/** What has been read of any other list, after its first page was read again. What was read beyond that page stays after it. */
export function reread<T extends { id: string }>(shown: PageOf<T> | null, first: PageOf<T>): PageOf<T> {
  const last = first.items.at(-1);
  const at = shown && last ? shown.items.findIndex(one => one.id === last.id) : -1;
  // Without that place in what is shown, the two cannot be joined, and the list starts again.
  return at < 0 || first.next === null || at + 1 === shown!.items.length
    ? first
    : joined(first, { items: shown!.items.slice(at + 1), next: shown!.next });
}

/** Any other list with the page after it. */
export function joined<T extends { id: string }>(shown: PageOf<T>, page: PageOf<T>): PageOf<T> {
  const known = new Set(shown.items.map(one => one.id));
  return { ...shown, items: [...shown.items, ...page.items.filter(one => !known.has(one.id))], next: page.next };
}
