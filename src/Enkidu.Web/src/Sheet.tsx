import { useLayoutEffect, useRef, type CSSProperties, type ReactNode } from 'react';
import { createPortal } from 'react-dom';

/**
 * A panel over the screen, shut by a press beside it or the phone's back gesture. Given where a field is, a computer opens
 * it there instead.
 */
export function Sheet({ label, onClose, under, children }: { label: string; onClose: () => void; under?: DOMRect; children: ReactNode }) {
  const dialog = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => {
    dialog.current?.showModal();
    // A phone would raise its keyboard over a list that has only just been opened.
    if (document.activeElement?.matches('input[type=search]') && !matchMedia('(min-width: 900px)').matches) {
      dialog.current?.focus();
    }
  }, []);

  // Set outside a form the field may be in, so that nothing typed here sends it.
  return createPortal(
    <dialog
      ref={dialog}
      tabIndex={-1}
      className={under ? 'sheet under' : 'sheet'}
      style={under && placed(under)}
      aria-label={label}
      onClose={onClose}
      onClick={event => event.target === dialog.current && onClose()}
    >
      <div className="inner">{children}</div>
    </dialog>,
    document.body,
  );
}

// Under the field, or over it where there is little room under and more over.
function placed(field: DOMRect): CSSProperties {
  const below = innerHeight - field.bottom;
  const over = below < 320 && field.top > below;
  return {
    '--left': `${field.left}px`,
    '--width': `${field.width}px`,
    '--top': over ? 'auto' : `${field.bottom + 6}px`,
    '--bottom': over ? `${innerHeight - field.top + 6}px` : 'auto',
    '--room': `${(over ? field.top : below) - 16}px`,
  } as CSSProperties;
}
