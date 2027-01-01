import { Fragment, useState, type MouseEvent } from 'react';
import { Icon, type IconName } from './Icon';
import { Menu } from './Menu';
import type { Point } from './place';

/** One thing a menu offers. */
export interface Choice {
  label: string;
  icon: IconName;
  press?: () => void;
  /** Where a link goes, such as one that saves a file under the name of `download`. */
  href?: string;
  download?: string;
  /** It takes something away, so it stands apart from the rest. */
  bad?: boolean;
}

/** The menu of a list: the row that is held or right-clicked is lifted, with what can be done to its thing. */
export function useMenu<T>(label: string, choices: (thing: T) => Choice[]) {
  const [held, setHeld] = useState<{ thing: T; at: Point; box: DOMRect; row: Node } | null>(null);

  const hold = (thing: T) => (event: MouseEvent<HTMLElement>) => {
    // With nothing to offer, the browser's own menu is left to open.
    if (choices(thing).length === 0) {
      return;
    }

    event.preventDefault();
    const row = event.currentTarget;
    setHeld({ thing, at: { x: event.clientX, y: event.clientY }, box: row.getBoundingClientRect(), row: row.cloneNode(true) });
  };

  const offered = held ? choices(held.thing) : [];
  const menu = held && (
    <Menu
      label={label}
      at={held.at}
      lifted={{ box: held.box, row: <div className="row" ref={node => node?.replaceChildren(...held.row.cloneNode(true).childNodes)} /> }}
      onClose={() => setHeld(null)}
    >
      {offered.map((choice, index) => (
        <Fragment key={choice.label}>
          {choice.bad && index > 0 && !offered[index - 1]!.bad && <hr />}
          {choice.href ? (
            // Shut a moment later: a link taken away while it is pressed saves nothing.
            <a href={choice.href} download={choice.download} onClick={() => setTimeout(() => setHeld(null))}>
              <Icon name={choice.icon} />
              {choice.label}
            </a>
          ) : (
            <button
              type="button"
              className={choice.bad ? 'bad' : undefined}
              onClick={() => {
                setHeld(null);
                choice.press!();
              }}
            >
              <Icon name={choice.icon} />
              {choice.label}
            </button>
          )}
        </Fragment>
      ))}
    </Menu>
  );

  return { hold, menu };
}
