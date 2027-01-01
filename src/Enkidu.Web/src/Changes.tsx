import { useState } from 'react';
import { changes } from './api';
import { Icon } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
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
  const { items, next, more, problem } = usePages(`${kind} ${spaceId}`, before => changes(kind, spaceId, before));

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
          {items?.length === 0 && <p className="note">No changes{kind && ` of this kind`} yet.</p>}
          {next && (
            <Older after={next} read={more}>
              Loading older changes…
            </Older>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
