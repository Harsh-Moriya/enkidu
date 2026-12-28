import { useState, type FormEvent } from 'react';
import { change, exportUrl, removeChat, said, type Change, type Conversation } from './api';
import { Sheet } from './Sheet';

/** What is done to a chat as a whole. */
export function ChatMenu({
  chat,
  onChange,
  onGone,
  onClose,
}: {
  chat: Conversation;
  onChange: (changed: Conversation) => void;
  /** The chat is no longer in the list, so its screen is left. */
  onGone: () => void;
  onClose: () => void;
}) {
  const [step, setStep] = useState<'rows' | 'rename' | 'delete'>('rows');
  const [title, setTitle] = useState(chat.title ?? '');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setProblem('');
    try {
      await action();
      onClose();
    } catch (failure) {
      setProblem(said(failure));
      setBusy(false);
    }
  }

  const apply = (asked: Change) => attempt(async () => onChange(await change(chat.id, asked)));

  function rename(event: FormEvent) {
    event.preventDefault();
    void apply({ title: title.trim() });
  }

  const row = (label: string, press: () => void) => (
    <button type="button" className="row" disabled={busy} onClick={press}>
      <span className="t">{label}</span>
    </button>
  );

  return (
    <Sheet label="Chat menu" onClose={onClose}>
      {step === 'rows' && (
        <>
          <div className="list">
            {row('Rename', () => setStep('rename'))}
            {/* Shut a moment later: a link taken away while it is pressed saves nothing. */}
            <a className="row" href={exportUrl(chat.id)} download={`${chat.title ?? 'chat'}.md`} onClick={() => setTimeout(onClose)}>
              <span className="t">Export</span>
            </a>
            {chat.archivedAt
              ? row('Unarchive', () => void apply({ archived: false }))
              : row(
                  'Archive',
                  () =>
                    void attempt(async () => {
                      await change(chat.id, { archived: true });
                      onGone();
                    }),
                )}
          </div>
          <button type="button" className="btn bad" onClick={() => setStep('delete')}>
            Delete chat
          </button>
        </>
      )}
      {step === 'rename' && (
        <form className="asked" onSubmit={rename}>
          <label className="lbl">
            Title
            <input className="input" autoFocus required value={title} onChange={event => setTitle(event.target.value)} />
          </label>
          <button className="btn go" disabled={busy || !title.trim()}>
            Save
          </button>
        </form>
      )}
      {step === 'delete' && (
        <>
          <p>Delete this chat and everything in it? It cannot be undone.</p>
          <div className="acts">
            <button
              type="button"
              className="btn bad"
              disabled={busy}
              onClick={() =>
                void attempt(async () => {
                  await removeChat(chat.id);
                  onGone();
                })
              }
            >
              Delete for good
            </button>
            <button type="button" className="btn" onClick={onClose}>
              Keep
            </button>
          </div>
        </>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
    </Sheet>
  );
}
