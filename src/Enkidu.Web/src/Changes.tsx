import { useEffect, useState } from 'react';
import { changes, said, type LoggedChange } from './api';
import { Icon } from './Icon';
import { when } from './names';
import { PageBar } from './PageBar';

const kinds: [string, string][] = [
  ['', 'All'],
  ['memory', 'Memory'],
  ['knowledge', 'Knowledge'],
  ['skill', 'Skill'],
  ['agent', 'Agent'],
  ['space', 'Space'],
];

// As many as are read at first, and the most the service gives.
const few = 50;
const most = 500;

/** What was changed in memory, knowledge, skills, agents and spaces, newest first. */
export function Changes({ wide }: { wide: boolean }) {
  const [kind, setKind] = useState('');
  const [limit, setLimit] = useState(few);
  const [listed, setListed] = useState<LoggedChange[] | null>(null);
  const [problem, setProblem] = useState('');

  useEffect(() => {
    let wanted = true;
    setProblem('');
    changes(kind, limit).then(
      list => wanted && setListed(list),
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [kind, limit]);

  return (
    <>
      <PageBar title="Changes" sub="newest first" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <div className="chips">
            {kinds.map(([value, label]) => (
              <button
                key={value}
                type="button"
                aria-pressed={kind === value}
                onClick={() => {
                  setListed(null);
                  setLimit(few);
                  setKind(value);
                }}
              >
                {label}
              </button>
            ))}
          </div>
          {listed && listed.length > 0 && (
            <div className="list">
              {listed.map(one => (
                <a key={one.id} className="row" href={`#/change/${one.id}`}>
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
          {listed?.length === 0 && <p className="note">No changes{kind && ` of this kind`} yet.</p>}
          {listed?.length === few && limit === few && (
            <button type="button" className="btn" onClick={() => setLimit(most)}>
              Show older
            </button>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
