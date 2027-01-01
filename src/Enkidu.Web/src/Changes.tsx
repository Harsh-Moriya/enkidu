import { useState } from 'react';
import { changes, undoChange, type LoggedChange } from './api';
import { Confirm } from './Confirm';
import { Icon } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { go } from './route';
import { useMenu } from './useMenu';
import { usePages } from './usePages';

const kinds: [string, string][] = [
  ['', 'All'],
  ['memory', 'Memory'],
  ['knowledge', 'Knowledge'],
  ['skill', 'Skill'],
  ['agent', 'Agent'],
  ['space', 'Space'],
];

/** What was changed in memory, knowledge, skills, agents and spaces, newest first; in one space, or everywhere. */
export function Changes({ spaceId, within, wide }: { spaceId: string | null; within: string | undefined; wide: boolean }) {
  const [kind, setKind] = useState('');
  // Counts what was undone from here: each undoing is a change of its own, at the top of the list.
  const [undone, setUndone] = useState(0);
  const { items, next, more, change, problem } = usePages(`${kind} ${spaceId}`, before => changes(kind, spaceId, before), undone);
  const [undoing, setUndoing] = useState<LoggedChange | null>(null);
  const [done, setDone] = useState('');
  const menu = useMenu<LoggedChange>('Change', one => [
    { label: 'Open', icon: 'next', press: () => go(`/change/${one.id}`) },
    ...(one.undoneAt ? [] : [{ label: 'Undo', icon: 'undo' as const, bad: true, press: () => setUndoing(one) }]),
  ]);

  return (
    <>
      <PageBar
        title="Changes"
        sub={spaceId ? `in ${within ?? 'a space'}` : 'newest first'}
        backTo={spaceId ? `/space/${spaceId}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          <div className="chips">
            {kinds.map(([value, label]) => (
              <button
                key={value}
                type="button"
                aria-pressed={kind === value}
                onClick={() => setKind(value)}
              >
                {label}
              </button>
            ))}
          </div>
          {items && items.length > 0 && (
            <div className="list">
              {items.map(one => (
                <a key={one.id} className="row holdable" href={`#/change/${one.id}`} onContextMenu={menu.hold(one)}>
                  <span>
                    <span className="t">{one.summary}</span>
                    <span className="small">{[one.kind, when(one.createdAt), one.space].filter(Boolean).join(' · ')}</span>
                  </span>
                  {one.undoneAt && <span className="tag">undone</span>}
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {items?.length === 0 && <p className="note">No changes{kind && ` of this kind`} yet.</p>}
          {next && (
            <Older after={next} read={more}>
              Loading older changes…
            </Older>
          )}
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {undoing && (
            <Confirm
              label="Undo change"
              question="Take this change back? It works only if the file is still as the change left it."
              yes="Undo"
              action={async () => {
                setDone((await undoChange(undoing.id)).message);
                change(items => items.map(one => (one.id === undoing.id ? { ...one, undoneAt: new Date().toISOString() } : one)));
                setUndone(count => count + 1);
              }}
              onClose={() => setUndoing(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
