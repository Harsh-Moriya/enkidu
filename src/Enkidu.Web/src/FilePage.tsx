import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { changeFile, fileOf, removeFile, said, type AgentFile } from './api';
import { Field } from './Field';
import { FileCard } from './FileCard';
import { insideFiles } from './libraryFields';
import { when } from './names';
import { PageBar } from './PageBar';
import { Sheet } from './Sheet';

/** One file: what is known about it, saving or sharing it, and changing or removing it. */
export function FilePage({ id }: { id: string }) {
  const [file, setFile] = useState<AgentFile | null>(null);
  const [asking, setAsking] = useState<'move' | 'describe' | 'remove' | null>(null);
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  useEffect(() => void fileOf(id).then(setFile, failure => setProblem(said(failure))), [id]);

  async function attempt(action: () => Promise<AgentFile>) {
    setBusy(true);
    setProblem('');
    try {
      setFile(await action());
      setAsking(null);
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  function ask(what: 'move' | 'describe' | 'remove', value = '') {
    setTyped(value);
    setProblem('');
    setAsking(what);
  }

  function save(event: FormEvent) {
    event.preventDefault();
    void attempt(() => changeFile(id, asking === 'move' ? { path: typed.trim() } : { description: typed.trim() }));
  }

  const facts: [string, ReactNode][] = file
    ? [
        ['Holds', file.description],
        ['From', file.conversationId && <a href={`#/chat/${file.conversationId}`}>{file.conversationTitle ?? 'a chat'}</a>],
        ['Task', file.task],
        ['Folder', file.path.slice(0, file.path.lastIndexOf('/'))],
        ['Changed', when(file.updatedAt)],
      ]
    : [];
  const present = file?.state === 'present';

  return (
    <>
      <PageBar title={file?.name ?? 'File'} sub={file && !present ? file.state : undefined} backTo="/files" />
      <div className="scroll">
        <div className="narrow">
          {file && (
            <>
              <dl className="card facts">
                {facts.map(
                  ([label, value]) =>
                    value && (
                      <div key={label}>
                        <dt>{label}</dt>
                        <dd>{value}</dd>
                      </div>
                    ),
                )}
              </dl>
              {/* Keyed by the name, so that what failed for the old one is not said of the new. */}
              {present && <FileCard key={file.name} url={`/v1/files/${file.id}/content`} name={file.name} size={file.sizeBytes} />}
              {file.state !== 'removed' && (
                <div className="choices">
                  {present && (
                    <button type="button" className="btn" onClick={() => ask('move', insideFiles(file.path))}>
                      Rename or move
                    </button>
                  )}
                  <button type="button" className="btn" onClick={() => ask('describe', file.description ?? '')}>
                    Describe
                  </button>
                  <button type="button" className="btn bad" onClick={() => ask('remove')}>
                    Remove
                  </button>
                </div>
              )}
            </>
          )}
          {!asking && (
            <p className="problem" role="alert">
              {problem}
            </p>
          )}
          {asking && file && (
            <Sheet
              label={asking === 'move' ? 'Rename or move file' : asking === 'describe' ? 'Describe file' : 'Remove file'}
              onClose={() => setAsking(null)}
            >
              {asking === 'remove' ? (
                <>
                  <p>
                    Remove {file.name}? {present ? 'It moves into removed/ in its files folder on the server, and is not deleted.' : 'The file is gone already.'}
                  </p>
                  <div className="acts">
                    <button type="button" className="btn bad" disabled={busy} onClick={() => void attempt(() => removeFile(id))}>
                      Remove it
                    </button>
                    <button type="button" className="btn" onClick={() => setAsking(null)}>
                      Keep
                    </button>
                  </div>
                </>
              ) : (
                <form className="asked" onSubmit={save}>
                  <Field label={asking === 'move' ? 'New path' : 'What it holds'} id="typed">
                    <input
                      id="typed"
                      className="input"
                      autoFocus
                      required={asking === 'move'}
                      autoCapitalize={asking === 'move' ? 'off' : undefined}
                      value={typed}
                      onChange={event => setTyped(event.target.value)}
                    />
                  </Field>
                  <button className="btn go" disabled={busy}>
                    {asking === 'move' ? 'Move it' : 'Save'}
                  </button>
                </form>
              )}
              <p className="problem" role="alert">
                {problem}
              </p>
            </Sheet>
          )}
        </div>
      </div>
    </>
  );
}
