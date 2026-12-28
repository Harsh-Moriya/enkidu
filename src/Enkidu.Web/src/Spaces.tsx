import { useEffect, useState } from 'react';
import { said, teamList, type Listed, type Space } from './api';
import { Icon } from './Icon';
import { PageBar } from './PageBar';
import { go } from './route';

/** The spaces there are, and what is wrong with those that cannot be used. */
export function Spaces({ wide }: { wide: boolean }) {
  const [listed, setListed] = useState<Listed<Space> | null>(null);
  const [problem, setProblem] = useState('');
  useEffect(() => void teamList<Space>('spaces').then(setListed, failure => setProblem(said(failure))), []);

  return (
    <>
      <PageBar title="Spaces" sub={listed ? `${listed.items.length}` : undefined} backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <button type="button" className="btn go" onClick={() => go('/spaces/new')}>
            New space
          </button>
          {listed && listed.items.length > 0 && (
            <div className="list">
              {listed.items.map(space => (
                <a key={space.id} className="row" href={`#/space/${space.id}`}>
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
        </div>
      </div>
    </>
  );
}
