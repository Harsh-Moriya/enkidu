import { useLayoutEffect, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { menuPlace, type Point } from './place';

/**
 * What can be done to a thing that was held or right-clicked, at the press. Shut as a sheet is, by a press beside it or
 * the phone's back gesture.
 */
export function Menu({
  label,
  at,
  lifted,
  onClose,
  children,
}: {
  label: string;
  at: Point;
  /** What was held, shown again where it stood, over the dimmed page. */
  lifted?: { box: DOMRect; row: ReactNode };
  onClose: () => void;
  children: ReactNode;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const pop = useRef<HTMLDivElement>(null);
  // A menu is made anew for each press, so it is placed once.
  useLayoutEffect(() => {
    dialog.current!.showModal();
    // Else the first choice would look picked.
    dialog.current!.focus();
    const menu = pop.current!;
    const { left, top } = menuPlace(
      at,
      { width: menu.offsetWidth, height: menu.offsetHeight },
      { width: innerWidth, height: innerHeight },
      lifted?.box,
    );
    menu.style.left = `${left}px`;
    menu.style.top = `${top}px`;
  }, []);

  return createPortal(
    <dialog
      ref={dialog}
      tabIndex={-1}
      className="menu"
      aria-label={label}
      onClose={onClose}
      onClick={event => event.target === dialog.current && onClose()}
    >
      {lifted && (
        <div className="lifted" style={{ left: lifted.box.left, top: lifted.box.top, width: lifted.box.width }}>
          {lifted.row}
        </div>
      )}
      <div className="pop" ref={pop}>
        {children}
      </div>
    </dialog>,
    document.body,
  );
}
