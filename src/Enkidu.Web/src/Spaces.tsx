import { useEffect, useState } from 'react';
import { said, teamList, type Listed, type Space } from './api';
import { DefinitionActions } from './DefinitionActions';
import { Icon } from './Icon';
import { go, goInstead } from './route';
import { useMenu } from './useMenu';

/** The spaces there are, and what is wrong with those that cannot be used. */
export function Spaces({
  spaces,
  open,
  wide,
  onChanged,
}: {
  spaces: Space[];
  open: string | null;
  wide: boolean;
  onChanged: () => Promise<unknown>;
}) {
  const [listed, setListed] = useState<Listed<Space> | null>(null);
  const [problem, setProblem] = useState('');
  // Read again whenever the names are, so that one made or removed beside the list shows.
  useEffect(() => void teamList<Space>('spaces').then(setListed, failure => setProblem(said(failure))), [spaces]);
  const [asking, setAsking] = useState<{ space: Space; first: 'rename' | 'remove' } | null>(null);
  const menu = useMenu<Space>('Space', space => [
    { label: 'Open', icon: 'next', press: () => go(`/space/${space.id}`) },
    { label: 'Rename', icon: 'pen', press: () => setAsking({ space, first: 'rename' }) },
    { label: 'Remove', icon: 'bin', bad: true, press: () => setAsking({ space, first: 'remove' }) },
  ]);

  return (
    <>
      {wide ? (
        <div className="top">
          <button type="button" className="btn go" onClick={() => go('/spaces/new')}>
            New space
          </button>
        </div>
      ) : (
        <header className="bar">
          <h1>Spaces</h1>
          <button type="button" className="icon" aria-label="New space" onClick={() => go('/spaces/new')}>
            <Icon name="plus" />
          </button>
        </header>
      )}
      <div className="scroll">
        {listed && listed.items.length > 0 && (
          <div className="list">
            {listed.items.map(space => (
              <a
                key={space.id}
                className="row holdable"
                href={`#/space/${space.id}`}
                aria-current={space.id === open ? 'page' : undefined}
                onContextMenu={menu.hold(space)}
              >
                <span>
                  <span className="t">{space.name}</span>
                  <span className="small">{space.description}</span>
                </span>
                <Icon name="next" />
              </a>
            ))}
          </div>
        )}
        {listed?.items.length === 0 && (
          <p className="note">No spaces yet. A space keeps the instructions, memory, agents and chats of one kind of work together.</p>
        )}
        {listed?.problems.map(one => (
          <p key={`${one.folder} ${one.reason}`} className="note problem">
            {one.folder}: {one.reason}
          </p>
        ))}
        <p className="problem" role="alert">
          {problem}
        </p>
        {menu.menu}
        {asking && (
          <DefinitionActions
            kind="spaces"
            name={asking.space.name}
            first={asking.first}
            onRenamed={async () => {
              await onChanged();
            }}
            onRemoved={async () => {
              await onChanged();
              // The screen of the removed one is beside the list on a computer.
              if (asking.space.id === open) {
                goInstead('/spaces');
              }
            }}
            onClose={() => setAsking(null)}
          />
        )}
      </div>
    </>
  );
}
