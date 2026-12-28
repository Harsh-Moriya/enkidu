import { useEffect, useState, type FormEvent } from 'react';
import { approveSuggestion, editSuggestion, Refusal, rejectSuggestion, said, suggestions, type Suggestion } from './api';
import { Diff } from './Diff';
import { PageBar } from './PageBar';
import { Sheet } from './Sheet';

/** One suggestion: why it was made, what it would change, and the answer to it. */
export function SuggestionPage({
  id,
  waiting,
  onChanged,
}: {
  id: string;
  waiting: Suggestion[] | null;
  onChanged: () => Promise<void>;
}) {
  const open = waiting?.find(one => one.id === id);
  // Looked for among the rejected ones when it is not waiting; null when it is in neither.
  const [turnedDown, setTurnedDown] = useState<Suggestion | null | undefined>(undefined);
  const [asking, setAsking] = useState<'edit' | 'reject' | null>(null);
  const [text, setText] = useState('');
  const [description, setDescription] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<{ message: string; applied: boolean } | null>(null);
  const [problem, setProblem] = useState('');
  const sought = waiting !== null && !open;

  useEffect(() => {
    if (sought) {
      suggestions('rejected').then(
        list => setTurnedDown(list.find(one => one.id === id) ?? null),
        failure => setProblem(said(failure)),
      );
    }
  }, [id, sought]);

  const item = open ?? turnedDown;

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setProblem('');
    try {
      await action();
    } catch (failure) {
      setProblem(
        failure instanceof Refusal && failure.code === 'suggestion_changed'
          ? 'It had changed since you saw it. This is how it reads now.'
          : said(failure),
      );
      // What is shown is read again, so that the next answer is to what is there now.
      await onChanged().catch(() => {});
    }

    setAsking(null);
    setBusy(false);
  }

  const approve = async (shown: string) => {
    const { message } = await approveSuggestion(id, shown);
    setDone({ message, applied: true });
    await onChanged();
  };

  function save(event: FormEvent) {
    event.preventDefault();
    void attempt(async () => {
      const saved = await editSuggestion(id, { text: text || undefined, description: description || undefined });
      if (saved.shown) {
        await approve(saved.shown);
      } else {
        await onChanged();
      }
    });
  }

  const reject = () =>
    attempt(async () => {
      const { message } = await rejectSuggestion(id, note.trim());
      setDone({ message, applied: false });
      await onChanged();
    });

  return (
    <>
      <PageBar title="Suggestion" sub={item ? `${item.kind} · ${item.action}` : undefined} backTo="/suggestions" />
      <div className="scroll">
        <div className="narrow">
          {done ? (
            <>
              <p className="note said" role="status">
                {done.message}
              </p>
              {done.applied && (
                <a className="btn" href="#/changes">
                  See changes, and undo
                </a>
              )}
            </>
          ) : (
            <>
              {item === null && <p className="note">This suggestion is not waiting any more.</p>}
              {item && (
                <>
                  <div className="card">
                    <p>
                      <strong>{item.subject}</strong>
                    </p>
                    <p className="written">{item.reason}</p>
                    {item.conversationId && (
                      <p>
                        From <a href={`#/chat/${item.conversationId}`}>{item.conversationTitle ?? 'a chat'}</a>
                      </p>
                    )}
                    {item.space && <p>In the space {item.space}</p>}
                  </div>
                  {item.status === 'rejected' ? (
                    <>
                      <div className="card">
                        <h2>
                          It would have: {item.action} {item.kind} {item.target}
                        </h2>
                        {item.match && <p className="written">The line with: {item.match}</p>}
                        <p className="written">{item.text ?? item.description}</p>
                      </div>
                      <p className="note">{item.note ? `You rejected this, and said: ${item.note}` : 'You rejected this.'}</p>
                    </>
                  ) : (
                    <>
                      {item.problem && <p className="note problem">Cannot be applied now: {item.problem}</p>}
                      {item.diff && <Diff text={item.diff} />}
                      <div className="choices">
                        <button
                          type="button"
                          className="btn go"
                          disabled={busy || !item.shown}
                          onClick={() => void attempt(() => approve(item.shown!))}
                        >
                          Approve
                        </button>
                        {(item.text !== null || item.description !== null) && (
                          <button
                            type="button"
                            className="btn"
                            disabled={busy}
                            onClick={() => {
                              setText(item.text ?? '');
                              setDescription(item.description ?? '');
                              setAsking('edit');
                            }}
                          >
                            Edit
                          </button>
                        )}
                        <button type="button" className="btn bad" disabled={busy} onClick={() => setAsking('reject')}>
                          Reject
                        </button>
                      </div>
                    </>
                  )}
                </>
              )}
            </>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
      {open && asking === 'edit' && (
        <Sheet label="Edit suggestion" onClose={() => setAsking(null)}>
          <form className="asked" onSubmit={save}>
            {open.text !== null && (
              <label className="lbl">
                Text to write
                <textarea className="input" rows={6} required value={text} onChange={event => setText(event.target.value)} />
              </label>
            )}
            {open.description !== null && (
              <label className="lbl">
                Description
                <input className="input" required value={description} onChange={event => setDescription(event.target.value)} />
              </label>
            )}
            <button className="btn go" disabled={busy}>
              Save and approve
            </button>
          </form>
        </Sheet>
      )}
      {open && asking === 'reject' && (
        <Sheet label="Reject suggestion" onClose={() => setAsking(null)}>
          <label className="lbl">
            Why (optional)
            <input className="input" value={note} onChange={event => setNote(event.target.value)} />
          </label>
          <p className="note">The same one is not suggested again.</p>
          <button type="button" className="btn bad" disabled={busy} onClick={() => void reject()}>
            Reject it
          </button>
        </Sheet>
      )}
    </>
  );
}
