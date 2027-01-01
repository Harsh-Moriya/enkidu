import { useState } from 'react';
import { filesIn, removeFile, type AgentFile, type Named } from './api';
import { Confirm } from './Confirm';
import { FileAsk } from './FileAsk';
import { iconOf, sizeOf } from './files';
import { Icon, Lead } from './Icon';
import { when } from './names';
import { Older } from './Older';
import { PageBar } from './PageBar';
import { counted, toEach } from './selection';
import { go, goInstead } from './route';
import { useMenu, type Choice } from './useMenu';
import { PickActions, PickHead, SelectButton, useSelection } from './useSelection';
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
  const selection = useSelection<AgentFile>(items ?? [], file => file.id);
  const [removing, setRemoving] = useState<AgentFile[] | null>(null);
  const [left, setLeft] = useState('');
  const menu = useMenu<AgentFile>('File', file => {
    const ask = (what: 'move' | 'describe' | 'remove') => () => setAsking({ file, what });
    const there: Choice[] = [
      { label: 'Describe', icon: 'text', press: ask('describe') },
      { label: 'Remove', icon: 'bin', bad: true, press: ask('remove') },
    ];
    return [
      { label: 'Open', icon: 'next', press: () => go(`/file/${file.id}`) },
      ...(file.state === 'present' ? [{ label: 'Move', icon: 'pen', press: ask('move') } as Choice] : []),
      ...(file.state === 'removed' ? [] : [{ label: 'Select', icon: 'list', press: () => selection.start(file) } as Choice, ...there]),
    ];
  });

  async function remove(files: AgentFile[]) {
    setLeft('');
    const { done, problem } = await toEach(files, file => file.name, file => removeFile(file.id));
    const gone = new Set(done.map(file => file.id));
    change(items => items.filter(file => !gone.has(file.id)));
    selection.stop();
    setLeft(problem);
  }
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
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : (
        <PageBar
          title="Files"
          sub={total === null ? undefined : counted(total, 'file')}
          backTo={space ? `/space/${space.id}` : wide ? undefined : '/more'}
          // What was removed already has nothing left to be done to it here.
          action={state !== 'removed' && !!items?.length && <SelectButton onStart={() => selection.start()} />}
        />
      )}
      <div className="scroll">
        <div className="narrow">
          {!selection.on && chips('State', states, state, value => [value, where])}
          {!selection.on && chips('From', places, where, value => [state, value])}
          {left && (
            <p className="note problem" role="alert">
              {left}
            </p>
          )}
          {items && items.length > 0 && (
            <div className="list">
              {items.map(file => {
                const inside = (
                  <>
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
                  </>
                );
                return selection.on ? (
                  selection.row(file, inside)
                ) : (
                  <a key={file.id} className="row holdable" href={`#/file/${file.id}`} onContextMenu={menu.hold(file)}>
                    {inside}
                  </a>
                );
              })}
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
      {selection.on && (
        <PickActions
          count={selection.chosen.length}
          actions={[{ label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(selection.chosen) }]}
        />
      )}
      {removing && (
        <Confirm
          label="Remove files"
          question={`Remove ${counted(removing.length, 'file')}? ${removing.length === 1 ? 'It moves' : 'They move'} into removed/ in the files folder on the server, and ${removing.length === 1 ? 'is' : 'are'} not deleted.`}
          yes="Remove"
          action={() => remove(removing)}
          onClose={() => setRemoving(null)}
        />
      )}
    </>
  );
}
