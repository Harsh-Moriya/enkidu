import { useEffect, useState } from 'react';
import { filesIn, said, type AgentFile, type Named } from './api';
import { iconOf, sizeOf } from './files';
import { Icon, Lead } from './Icon';
import { when } from './names';
import { PageBar } from './PageBar';
import { goInstead } from './route';

const states: [string, string][] = [
  ['present', 'Present'],
  ['missing', 'Missing'],
  ['removed', 'Removed'],
];

/** The files agents made or that were put in a files folder, newest first. */
export function FileList({
  state,
  where,
  spaces,
  wide,
}: {
  state: string;
  /** Empty for all, none for those in no space, tasks for those a task made, or a space's id. */
  where: string;
  spaces: Named[];
  wide: boolean;
}) {
  const [listed, setListed] = useState<AgentFile[] | null>(null);
  const [problem, setProblem] = useState('');
  useEffect(() => void filesIn(state).then(setListed, failure => setProblem(said(failure))), [state]);

  const shown = listed?.filter(file =>
    where === 'none' ? !file.spaceId : where === 'tasks' ? file.taskId : !where || file.spaceId === where,
  );
  const space = spaces.find(one => one.id === where);
  const places: [string, string][] = [
    ['', 'All'],
    ['none', 'No space'],
    ...spaces.map(one => [one.id, one.name] as [string, string]),
    ['tasks', 'From tasks'],
  ];
  const chips = (label: string, options: [string, string][], chosen: string, to: (value: string) => [string, string]) => (
    <div className="chips" role="group" aria-label={label}>
      {options.map(([value, name]) => (
        <button
          key={value}
          type="button"
          aria-pressed={value === chosen}
          onClick={() => {
            const [state, where] = to(value);
            goInstead(`/files?${new URLSearchParams({ state, where })}`);
          }}
        >
          {name}
        </button>
      ))}
    </div>
  );

  return (
    <>
      <PageBar
        title="Files"
        sub={shown ? `${shown.length} ${shown.length === 1 ? 'file' : 'files'}` : undefined}
        backTo={space ? `/space/${space.id}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          {chips('State', states, state, value => [value, where])}
          {chips('From', places, where, value => [state, value])}
          {shown && shown.length > 0 && (
            <div className="list">
              {shown.map(file => (
                <a key={file.id} className="row" href={`#/file/${file.id}`}>
                  <Lead icon={iconOf(file.name)} />
                  <span>
                    <span className="t">{file.name}</span>
                    <span className="small">
                      {[sizeOf(file.sizeBytes), file.task ? `task ${file.task}` : file.conversationTitle, when(file.updatedAt)]
                        .filter(Boolean)
                        .join(' · ')}
                    </span>
                  </span>
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {shown?.length === 0 && <p className="note">No files here.</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
