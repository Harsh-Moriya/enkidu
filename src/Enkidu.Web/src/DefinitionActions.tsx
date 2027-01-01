import { useState, type FormEvent } from 'react';
import { changeDefinition, removeDefinition, said, type Kind } from './api';
import { Sheet } from './Sheet';

/** Renaming a space or an agent, and taking it away: its buttons, or only what was asked for from a list. */
export function DefinitionActions({
  kind,
  name,
  first,
  onRenamed,
  onRemoved,
  onClose,
}: {
  kind: Kind;
  /** As it is addressed: space:name for an agent of a space. */
  name: string;
  /** What was asked for where the buttons were not shown, as from a list. */
  first?: 'rename' | 'remove';
  onRenamed: (message: string) => Promise<void>;
  onRemoved: () => Promise<void>;
  onClose?: () => void;
}) {
  const own = name.slice(name.indexOf(':') + 1);
  const [asking, setAsking] = useState<'rename' | 'remove' | null>(first ?? null);
  const [asked, setAsked] = useState(own);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const what = kind === 'spaces' ? 'space' : 'agent';

  function shut() {
    setAsking(null);
    onClose?.();
  }

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setProblem('');
    try {
      await action();
      shut();
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  function rename(event: FormEvent) {
    event.preventDefault();
    void attempt(async () => {
      const { message } = await changeDefinition(kind, name, { name: asked.trim() });
      await onRenamed(message);
    });
  }

  const remove = () =>
    attempt(async () => {
      await removeDefinition(kind, name);
      await onRemoved();
    });

  return (
    <>
      {!first && (
        <div className="choices">
          <button
            type="button"
            className="btn"
            onClick={() => {
              setAsked(own);
              setProblem('');
              setAsking('rename');
            }}
          >
            Rename
          </button>
          <button
            type="button"
            className="btn bad"
            onClick={() => {
              setProblem('');
              setAsking('remove');
            }}
          >
            Remove
          </button>
        </div>
      )}
      {asking && (
        <Sheet label={`${asking === 'rename' ? 'Rename' : 'Remove'} ${what}`} onClose={shut}>
          {asking === 'rename' ? (
            <form className="asked" onSubmit={rename}>
              <label className="lbl">
                New name
                <input className="input" autoFocus required autoCapitalize="off" value={asked} onChange={event => setAsked(event.target.value)} />
              </label>
              <button className="btn go" disabled={busy || !asked.trim()}>
                Save the name
              </button>
            </form>
          ) : (
            <>
              <p>
                Remove {name}? Its folder is moved to removed/ on the server, and not deleted.
                {kind === 'spaces' ? ' Its agents, skills and memory go with it.' : ' Its memory goes with it.'}
              </p>
              <div className="acts">
                <button type="button" className="btn bad" disabled={busy} onClick={() => void remove()}>
                  Remove it
                </button>
                <button type="button" className="btn" onClick={shut}>
                  Keep
                </button>
              </div>
            </>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </Sheet>
      )}
    </>
  );
}
