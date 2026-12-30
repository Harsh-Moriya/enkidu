import { useEffect, useRef, useState, type ReactNode } from 'react';

/** Stands at the end of what has been read, and reads on as that end comes near. */
export function Older({ after, read, children }: { after: string; read: () => Promise<unknown>; children: ReactNode }) {
  const here = useRef<HTMLParagraphElement>(null);
  const latest = useRef(read);
  latest.current = read;
  const [failed, setFailed] = useState(false);
  const [tries, setTries] = useState(0);

  // Watched anew from each place read up to, so that a screen not yet filled is read on at once.
  useEffect(() => {
    let reading = false;
    const watch = new IntersectionObserver(
      entries => {
        if (!reading && entries.some(entry => entry.isIntersecting)) {
          reading = true;
          setFailed(false);
          // One that failed is also tried again when this is next come to.
          void latest
            .current()
            .catch(() => setFailed(true))
            .finally(() => (reading = false));
        }
      },
      { root: here.current!.closest('.scroll'), rootMargin: '300px' },
    );
    watch.observe(here.current!);
    return () => watch.disconnect();
  }, [after, tries]);

  return (
    <p className="note" ref={here}>
      {failed ? (
        // Where the loading words stood, so that it is not left under the bar at the foot of a phone.
        <button type="button" className="btn" onClick={() => setTries(tries + 1)}>
          Could not load older ones. Try again
        </button>
      ) : (
        children
      )}
    </p>
  );
}
