import { useEffect, useRef, type ReactNode } from 'react';

/** Stands at the end of what has been read, and reads on as that end comes near. */
export function Older({ after, read, children }: { after: string; read: () => Promise<unknown>; children: ReactNode }) {
  const here = useRef<HTMLParagraphElement>(null);
  const latest = useRef(read);
  latest.current = read;

  // Watched anew from each place read up to, so that a screen not yet filled is read on at once.
  useEffect(() => {
    let reading = false;
    const watch = new IntersectionObserver(
      entries => {
        if (!reading && entries.some(entry => entry.isIntersecting)) {
          reading = true;
          // One that failed is tried again when this is next come to.
          void latest
            .current()
            .catch(() => {})
            .finally(() => (reading = false));
        }
      },
      { root: here.current!.closest('.scroll'), rootMargin: '300px' },
    );
    watch.observe(here.current!);
    return () => watch.disconnect();
  }, [after]);

  return (
    <p className="note" ref={here}>
      {children}
    </p>
  );
}
