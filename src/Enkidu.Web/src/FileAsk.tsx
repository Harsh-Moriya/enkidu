import { useState, type FormEvent } from 'react';
import { changeFile, removeFile, said, type AgentFile } from './api';
import { Field } from './Field';
import { insideFiles } from './libraryFields';
import { Sheet } from './Sheet';

/** What is asked before a file is moved, described or removed. */
export function FileAsk({
  file,
  what,
  onDone,
  onClose,
}: {
  file: AgentFile;
  what: 'move' | 'describe' | 'remove';
  onDone: (file: AgentFile) => void;
  onClose: () => void;
}) {
  const [typed, setTyped] = useState(what === 'move' ? insideFiles(file.path) : (file.description ?? ''));
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function attempt(action: () => Promise<AgentFile>) {
    setBusy(true);
    setProblem('');
    try {
      onDone(await action());
      onClose();
    } catch (failure) {
      setProblem(said(failure));
      setBusy(false);
    }
  }

  function save(event: FormEvent) {
    event.preventDefault();
    void attempt(() => changeFile(file.id, what === 'move' ? { path: typed.trim() } : { description: typed.trim() }));
  }

  return (
    <Sheet label={what === 'move' ? 'Rename or move file' : what === 'describe' ? 'Describe file' : 'Remove file'} onClose={onClose}>
      {what === 'remove' ? (
        <>
          <p>
            Remove {file.name}?{' '}
            {file.state === 'present' ? 'It moves into removed/ in its files folder on the server, and is not deleted.' : 'The file is gone already.'}
          </p>
          <div className="acts">
            <button type="button" className="btn bad" disabled={busy} onClick={() => void attempt(() => removeFile(file.id))}>
              Remove it
            </button>
            <button type="button" className="btn" onClick={onClose}>
              Keep
            </button>
          </div>
        </>
      ) : (
        <form className="asked" onSubmit={save}>
          <Field label={what === 'move' ? 'New path' : 'What it holds'} id="typed">
            <input
              id="typed"
              className="input"
              autoFocus
              required={what === 'move'}
              autoCapitalize={what === 'move' ? 'off' : undefined}
              value={typed}
              onChange={event => setTyped(event.target.value)}
            />
          </Field>
          <button className="btn go" disabled={busy}>
            {what === 'move' ? 'Move it' : 'Save'}
          </button>
        </form>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
    </Sheet>
  );
}
