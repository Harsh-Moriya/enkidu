import { useEffect, useRef, useState } from 'react';
import { said } from './api';
import { joined, reread, type PageOf } from './pages';

/** A list that is read a page at a time. */
export function usePages<T extends { id: string }>(
  /** What is listed: another one starts the list again. */
  key: string,
  read: (before?: string) => Promise<PageOf<T>>,
  /** When this changes, the top is read again, and what was read beyond it stays. */
  again?: unknown,
) {
  const [listed, setListed] = useState<{ key: string; list: PageOf<T> } | null>(null);
  const [problem, setProblem] = useState('');
  const latest = useRef(read);
  latest.current = read;

  useEffect(() => {
    let wanted = true;
    setProblem('');
    latest.current().then(
      first => wanted && setListed(now => ({ key, list: reread(now?.key === key ? now.list : null, first) })),
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [key, again]);

  const list = listed?.key === key ? listed.list : null;

  async function more() {
    const page = await latest.current(list!.next!);
    setListed(now => (now?.key === key ? { key, list: joined(now.list, page) } : now));
  }

  return { items: list?.items ?? null, next: list?.next ?? null, total: list?.total ?? null, more, problem };
}
