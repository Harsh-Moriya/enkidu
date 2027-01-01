import { useState } from 'react';
import { filesIn, type AgentFile, type Named } from './api';
import { FileAsk } from './FileAsk';
import { iconOf, sizeOf } from './files';
import { Icon, Lead } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { go, goInstead } from './route';
import { useMenu, type Choice } from './useMenu';
import { usePages } from './usePages';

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
  const { items, next, total, more, change, problem } = usePages(`${state} ${where}`, before => filesIn(state, where, before));
  const [asking, setAsking] = useState<{ file: AgentFile; what: 'move' | 'describe' | 'remove' } | null>(null);
  const menu = useMenu<AgentFile>('File', file => {
    const ask = (what: 'move' | 'describe' | 'remove') => () => setAsking({ file, what });
    const there: Choice[] = [
      { label: 'Describe', icon: 'text', press: ask('describe') },
      { label: 'Remove', icon: 'bin', bad: true, press: ask('remove') },
    ];
    return [
      { label: 'Open', icon: 'next', press: () => go(`/file/${file.id}`) },
      ...(file.state === 'present' ? [{ label: 'Move', icon: 'pen', press: ask('move') } as Choice] : []),
      ...(file.state === 'removed' ? [] : there),
    ];
  });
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
        sub={total === null ? undefined : `${total} ${total === 1 ? 'file' : 'files'}`}
        backTo={space ? `/space/${space.id}` : wide ? undefined : '/more'}
      />
      <div className="scroll">
        <div className="narrow">
          {chips('State', states, state, value => [value, where])}
          {chips('From', places, where, value => [state, value])}
          {items && items.length > 0 && (
            <div className="list">
              {items.map(file => (
                <a key={file.id} className="row holdable" href={`#/file/${file.id}`} onContextMenu={menu.hold(file)}>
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
          {next && (
            <Older after={next} read={more}>
              Loading older files…
            </Older>
          )}
          {items?.length === 0 && <p className="note">No files here.</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {asking && (
            <FileAsk
              file={asking.file}
              what={asking.what}
              // One that is no longer of the state being listed leaves the list.
              onDone={file => change(items => items.flatMap(one => (one.id !== file.id ? [one] : file.state === state ? [file] : [])))}
              onClose={() => setAsking(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
