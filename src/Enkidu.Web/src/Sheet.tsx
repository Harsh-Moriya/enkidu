import { useLayoutEffect, useRef, type ReactNode } from 'react';

/** A panel over the screen, shut by a press beside it or the phone's back gesture. */
export function Sheet({ label, onClose, children }: { label: string; onClose: () => void; children: ReactNode }) {
  const dialog = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => dialog.current?.showModal(), []);

  return (
    <dialog ref={dialog} className="sheet" aria-label={label} onClose={onClose} onClick={event => event.target === dialog.current && onClose()}>
      <div className="inner">{children}</div>
    </dialog>
  );
}
