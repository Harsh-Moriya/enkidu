import { useEffect, useState, type ReactNode } from 'react';
import { Icon } from './Icon';
import { allOrNone } from './selection';
import type { Choice } from './useMenu';

export type Selection<T> = ReturnType<typeof useSelection<T>>;

/** Picking several rows of a list, to do the same to all of them. */
export function useSelection<T>(things: T[], keyOf: (thing: T) => string) {
  // Null while nothing is being picked.
  const [picked, setPicked] = useState<ReadonlySet<string> | null>(null);
  const on = picked !== null;
  // Taken from what is listed now, so that what has gone is not counted.
  const chosen = things.filter(thing => picked?.has(keyOf(thing)));
  const stop = () => setPicked(null);

  useEffect(() => {
    if (!on) {
      return;
    }

    const key = (event: KeyboardEvent) => {
      // A sheet that is open takes Escape for itself.
      if (event.key === 'Escape' && !document.querySelector('dialog[open]')) {
        stop();
      }
    };
    addEventListener('keydown', key);
    return () => removeEventListener('keydown', key);
  }, [on]);

  function toggle(key: string) {
    setPicked(now => {
      const next = new Set(now);
      if (!next.delete(key)) {
        next.add(key);
      }

      return next;
    });
  }

  return {
    on,
    chosen,
    start: (thing?: T) => setPicked(new Set(thing === undefined ? [] : [keyOf(thing)])),
    stop,
    all: () => setPicked(now => allOrNone(things.map(keyOf), now ?? new Set())),
    /** The row of one of them while picking, which a press or a hold ticks. */
    row: (thing: T, inside: ReactNode) => {
      const key = keyOf(thing);
      const ticked = picked?.has(key) ?? false;
      return (
        <button
          key={key}
          type="button"
          role="checkbox"
          aria-checked={ticked}
          className="row picking holdable"
          onClick={() => toggle(key)}
          onContextMenu={event => {
            event.preventDefault();
            toggle(key);
          }}
        >
          <span className="tick" aria-hidden="true">
            {ticked && <Icon name="check" />}
          </span>
          {inside}
        </button>
      );
    },
  };
}

/** What starts picking, at the head of a list. */
export function SelectButton({ onStart }: { onStart: () => void }) {
  return (
    <button type="button" className="quiet" onClick={onStart}>
      Select
    </button>
  );
}

/** The head of a list while several are being picked. */
export function PickHead({ count, onAll, onStop }: { count: number; onAll: () => void; onStop: () => void }) {
  return (
    <header className="bar chat">
      <button type="button" className="icon" aria-label="Stop selecting" onClick={onStop}>
        <Icon name="cross" />
      </button>
      <h1>
        <span className="title">{count} selected</span>
      </h1>
      <button type="button" className="quiet" onClick={onAll}>
        All
      </button>
    </header>
  );
}

/** What can be done to those picked, which stands where a phone's places are. */
export function PickActions({ count, actions }: { count: number; actions: (Omit<Choice, 'press'> & { press: () => unknown })[] }) {
  const [busy, setBusy] = useState(false);
  return (
    <div className="pickbar" role="toolbar" aria-label="With the selected">
      {actions.map(action => (
        <button
          key={action.label}
          type="button"
          className={action.bad ? 'bad' : undefined}
          disabled={busy || count === 0}
          onClick={async () => {
            setBusy(true);
            await action.press();
            setBusy(false);
          }}
        >
          <Icon name={action.icon} />
          {action.label}
        </button>
      ))}
    </div>
  );
}
