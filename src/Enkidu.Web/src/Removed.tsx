import { useCallback, useEffect, useState } from 'react';
import { deleteAllRemoved, deleteRemoved, Refusal, removedText, removedThings, restoreRemoved, said, type RemovedEntry, type RemovedKind } from './api';
import { Confirm } from './Confirm';
import { sizeOf } from './files';
import { Lead } from './Icon';
import { when } from './names';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { goesBack, kindsAmong, removedKinds, wordOf } from './removedFields';
import { counted, toEach } from './selection';
import { Sheet } from './Sheet';
import { useMenu } from './useMenu';
import { PickActions, PickHead, SelectButton, useSelection } from './useSelection';

/** Everything that was moved aside, each to restore or delete for good. */
export function Removed({ wide }: { wide: boolean }) {
  const [items, setItems] = useState<RemovedEntry[] | null>(null);
  const [kind, setKind] = useState<RemovedKind | ''>('');
  const [chosen, setChosen] = useState<RemovedEntry | null>(null);
  const [all, setAll] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  const load = useCallback(async () => setItems(await removedThings()), []);
  useEffect(() => void load().catch(failure => setProblem(said(failure))), [load]);

  // A kind whose last one is gone is not filtered by any more.
  const kinds = items ? kindsAmong(items) : [];
  const filter = kinds.includes(kind as RemovedKind) ? (kind as RemovedKind) : '';
  const shown = items?.filter(entry => !filter || entry.kind === filter) ?? [];
  const size = items?.reduce((sum, entry) => sum + entry.sizeBytes, 0) ?? 0;
  const [deleting, setDeleting] = useState<RemovedEntry | null>(null);
  // Several that are to be deleted for good.
  const [deletingThese, setDeletingThese] = useState<string[] | null>(null);
  const selection = useSelection<RemovedEntry>(shown, entry => entry.path);
  const menu = useMenu<RemovedEntry>('Removed', entry => [
    ...(entry.canRestore && !entry.taken ? [{ label: 'Restore', icon: 'undo' as const, press: () => void restore(entry) }] : []),
    { label: 'Select', icon: 'list', press: () => selection.start(entry) },
    { label: 'Delete for good', icon: 'bin', bad: true, press: () => setDeleting(entry) },
  ]);

  async function restoreThese(entries: RemovedEntry[]) {
    setDone('');
    const { done, problem } = await toEach(
      entries,
      entry => entry.name,
      async entry => {
        if (!entry.canRestore || entry.taken) {
          throw new Refusal(entry.taken ? 'Something else has that name now.' : 'It cannot be put back.');
        }

        await confirmed(() => restoreRemoved(entry.path));
      },
    );
    selection.stop();
    await after(done.length === 0 ? '' : `Restored ${counted(done.length, 'thing')}.`);
    setProblem(problem);
  }

  async function restore(entry: RemovedEntry) {
    setDone('');
    setProblem('');
    try {
      await after((await confirmed(() => restoreRemoved(entry.path))).message);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }
  }

  async function after(message: string) {
    setChosen(null);
    setAll(false);
    setDone(message);
    setProblem('');
    await load();
  }

  return (
    <>
      {selection.on ? (
        <PickHead count={selection.chosen.length} onAll={selection.all} onStop={selection.stop} />
      ) : (
        <PageBar
          title="Removed"
          sub={items ? `${counted(items.length, 'thing')} · ${sizeOf(size)}` : undefined}
          backTo={wide ? undefined : '/more'}
          action={shown.length > 0 && <SelectButton onStart={() => selection.start()} />}
        />
      )}
      <div className="scroll">
        <div className="narrow">
          {!selection.on && kinds.length > 1 && (
            <div className="chips" role="group" aria-label="Kind">
              <button type="button" aria-pressed={!filter} onClick={() => setKind('')}>
                All
              </button>
              {kinds.map(one => (
                <button key={one} type="button" aria-pressed={filter === one} onClick={() => setKind(one)}>
                  {removedKinds[one].filter}
                </button>
              ))}
            </div>
          )}
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {problem && (
            <p className="problem" role="alert">
              {problem}
            </p>
          )}
          {items?.length === 0 && <p className="note">Nothing has been removed.</p>}
          {shown.length > 0 && (
            <div className="list">
              {shown.map(entry => {
                const inside = (
                  <>
                    <Lead icon={removedKinds[entry.kind].icon} />
                    <span>
                      <span className="t">{entry.name}</span>
                      <span className="small">{`${wordOf(entry)} · ${when(entry.removedAt)} · ${sizeOf(entry.sizeBytes)}`}</span>
                    </span>
                  </>
                );
                return selection.on ? (
                  selection.row(entry, inside)
                ) : (
                  <button
                    key={entry.path}
                    type="button"
                    className="row holdable"
                    onClick={() => {
                      setDone('');
                      setChosen(entry);
                    }}
                    onContextMenu={menu.hold(entry)}
                  >
                    {inside}
                  </button>
                );
              })}
            </div>
          )}
          {!selection.on && shown.length > 0 && (
            <button type="button" className="btn bad" onClick={() => setAll(true)}>
              {filter ? `Delete all ${removedKinds[filter].filter.toLowerCase()} for good` : 'Delete all for good'}
            </button>
          )}
        </div>
      </div>
      {selection.on && (
        <PickActions
          count={selection.chosen.length}
          actions={[
            { label: 'Restore', icon: 'undo', press: () => restoreThese(selection.chosen) },
            { label: 'Delete for good', icon: 'bin', bad: true, press: () => setDeletingThese(selection.chosen.map(entry => entry.path)) },
          ]}
        />
      )}
      {deletingThese && (
        <Confirm
          label="Delete for good"
          question={`Delete ${counted(deletingThese.length, 'thing')} for good? This cannot be undone.`}
          yes="Delete for good"
          action={async () => {
            const { message } = await deleteAllRemoved(deletingThese);
            selection.stop();
            await after(message);
          }}
          onClose={() => setDeletingThese(null)}
        />
      )}
      {menu.menu}
      {deleting && (
        <Confirm
          label={deleting.name}
          question={`Delete ${deleting.name} for good? It cannot be undone.`}
          yes="Delete for good"
          action={async () => after((await deleteRemoved(deleting.path)).message)}
          onClose={() => setDeleting(null)}
        />
      )}
      {chosen && <One entry={chosen} onClose={() => setChosen(null)} onDone={after} />}
      {all && <All paths={shown.map(entry => entry.path)} onClose={() => setAll(false)} onDone={after} />}
    </>
  );
}

/** One of them: what it is, where it goes back to and what is done with it. */
function One({ entry, onClose, onDone }: { entry: RemovedEntry; onClose: () => void; onDone: (message: string) => Promise<void> }) {
  const [text, setText] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  useEffect(() => void removedText(entry.path).then(setText, () => {}), [entry.path]);
  const back = goesBack(entry);

  async function attempt(action: () => Promise<{ message: string }>) {
    setBusy(true);
    setProblem('');
    try {
      await onDone((await action()).message);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  return (
    <Sheet label={entry.name} onClose={onClose}>
      <h2>{entry.name}</h2>
      <dl className="card facts">
        <div>
          <dt>What it was</dt>
          <dd>{`a ${wordOf(entry)}`}</dd>
        </div>
        <div>
          <dt>Removed</dt>
          <dd>{when(entry.removedAt)}</dd>
        </div>
        {back && (
          <div>
            <dt>Goes back to</dt>
            <dd>{back}</dd>
          </div>
        )}
      </dl>
      {entry.guessed && <p className="note">Nothing recorded where this was, so where it goes back to is read from its name.</p>}
      {entry.taken && <p className="note">Something else has that name now. Remove or rename it first.</p>}
      {text && <pre className="peek">{text}</pre>}
      {asking ? (
        <>
          <p>{`Delete ${entry.name} for good? It cannot be undone.`}</p>
          <div className="acts">
            <button type="button" className="btn bad" disabled={busy} onClick={() => void attempt(() => deleteRemoved(entry.path))}>
              Delete for good
            </button>
            <button type="button" className="btn" onClick={() => setAsking(false)}>
              Keep
            </button>
          </div>
        </>
      ) : (
        <div className="acts">
          <button
            type="button"
            className="btn go"
            disabled={busy || !entry.canRestore || entry.taken}
            onClick={() => void attempt(() => confirmed(() => restoreRemoved(entry.path)))}
          >
            Restore
          </button>
          <button type="button" className="btn bad" onClick={() => setAsking(true)}>
            Delete for good
          </button>
        </div>
      )}
      {problem && (
        <p className="problem" role="alert">
          {problem}
        </p>
      )}
    </Sheet>
  );
}

function All({ paths, onClose, onDone }: { paths: string[]; onClose: () => void; onDone: (message: string) => Promise<void> }) {
  const count = paths.length;
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  return (
    <Sheet label="Delete all for good" onClose={onClose}>
      <p>{`Delete ${count} ${count === 1 ? 'thing' : 'things'} for good? This cannot be undone.`}</p>
      <div className="acts">
        <button
          type="button"
          className="btn bad"
          disabled={busy}
          onClick={() => {
            setBusy(true);
            deleteAllRemoved(paths).then(
              result => onDone(result.message),
              failure => {
                setProblem(said(failure));
                setBusy(false);
              },
            );
          }}
        >
          Delete for good
        </button>
        <button type="button" className="btn" onClick={onClose}>
          Keep
        </button>
      </div>
      {problem && (
        <p className="problem" role="alert">
          {problem}
        </p>
      )}
    </Sheet>
  );
}
