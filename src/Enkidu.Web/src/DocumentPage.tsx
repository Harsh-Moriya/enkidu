import { useEffect, useState, type FormEvent } from 'react';
import { documentOf, said, writeDocument, type Doc } from './api';
import { Field } from './Field';
import { documentPath } from './libraryFields';
import { Markdown } from './Markdown';
import { dayOf } from './names';
import { PageBar } from './PageBar';
import { go, goInstead, told } from './route';
import { Sheet } from './Sheet';

/** One document: what it says, and moving or retiring it. */
export function DocumentPage({ path, spaceId }: { path: string; spaceId: string | null }) {
  const [read, setRead] = useState<{ info: Doc; text: string } | null>(null);
  const [done] = useState(told);
  const [asking, setAsking] = useState<'move' | 'retire' | null>(null);
  const [to, setTo] = useState(path);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  useEffect(() => void documentOf(path, spaceId).then(setRead, failure => setProblem(said(failure))), [path, spaceId]);

  const space = spaceId ? `&space=${spaceId}` : '';
  const list = spaceId ? `/knowledge?space=${spaceId}` : '/knowledge';

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setProblem('');
    try {
      await action();
    } catch (failure) {
      setProblem(said(failure));
      setBusy(false);
    }
  }

  function move(event: FormEvent) {
    event.preventDefault();
    void attempt(async () => {
      const destination = documentPath(to);
      const { message } = await writeDocument('PATCH', path, spaceId, { to: destination });
      goInstead(`/doc?path=${encodeURIComponent(destination)}${space}`, message);
    });
  }

  const retire = () =>
    attempt(async () => {
      const { message } = await writeDocument('DELETE', path, spaceId);
      goInstead(list, message);
    });

  return (
    <>
      <PageBar title={`${path}.md`} sub={read?.info.updated ? `updated ${dayOf(read.info.updated)}` : undefined} backTo={list} />
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {read && (
            <>
              <article className="card prose">
                <p className="small">{read.info.description}</p>
                <Markdown text={read.text} />
              </article>
              <div className="choices">
                <button type="button" className="btn" onClick={() => go(`/docform?path=${encodeURIComponent(path)}${space}`)}>
                  Edit
                </button>
                <button
                  type="button"
                  className="btn"
                  onClick={() => {
                    setTo(path);
                    setProblem('');
                    setAsking('move');
                  }}
                >
                  Move
                </button>
                <button
                  type="button"
                  className="btn bad"
                  onClick={() => {
                    setProblem('');
                    setAsking('retire');
                  }}
                >
                  Retire
                </button>
              </div>
            </>
          )}
          {!asking && (
            <p className="problem" role="alert">
              {problem}
            </p>
          )}
          {asking && (
            <Sheet label={asking === 'move' ? 'Move document' : 'Retire document'} onClose={() => setAsking(null)}>
              {asking === 'move' ? (
                <form className="asked" onSubmit={move}>
                  <Field label="New path" id="to">
                    <input id="to" className="input" autoFocus required autoCapitalize="off" value={to} onChange={event => setTo(event.target.value)} />
                  </Field>
                  <button className="btn go" disabled={busy}>
                    Move it
                  </button>
                </form>
              ) : (
                <>
                  <p>Retire {path}.md? It moves into removed/ on the server, where it is kept and no longer read.</p>
                  <div className="acts">
                    <button type="button" className="btn bad" disabled={busy} onClick={() => void retire()}>
                      Retire it
                    </button>
                    <button type="button" className="btn" onClick={() => setAsking(null)}>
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
        </div>
      </div>
    </>
  );
}
