import { useEffect, useState, type FormEvent } from 'react';
import { change, compact, exportUrl, filesOfChat, removeChat, said, type Change, type Compacted, type Conversation, type Detail } from './api';
import { Lead, type IconName } from './Icon';
import { percent, room } from './models';
import { Sheet } from './Sheet';

/** What is done to a chat as a whole. */
export function ChatMenu({
  chat,
  context,
  first,
  onModel = () => {},
  onCompacted = () => {},
  onChange,
  onGone,
  onClose,
}: {
  chat: Conversation;
  context?: Detail['context'];
  /** What was asked for where the rows were not shown, as from the list of chats. */
  first?: 'rename' | 'delete';
  onModel?: () => void;
  onCompacted?: () => void;
  onChange: (changed: Conversation) => void;
  /** The chat is no longer in the list, so its screen is left. */
  onGone: () => void;
  onClose: () => void;
}) {
  const [step, setStep] = useState<'rows' | 'rename' | 'delete'>(first ?? 'rows');
  const [title, setTitle] = useState(chat.title ?? '');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const [made, setMade] = useState('');
  const full = percent(context);
  const [files, setFiles] = useState<number | null>(null);
  useEffect(() => {
    if (!first) {
      filesOfChat(chat.id).then(
        ({ made, sent }) => setFiles(made.length + sent.length),
        () => {},
      );
    }
  }, [chat.id, first]);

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

  async function makeRoom() {
    setBusy(true);
    setProblem('');
    setMade('Summarizing the earlier messages…');
    try {
      setMade(summarized(await compact(chat.id)));
      onCompacted();
    } catch (failure) {
      setMade('');
      setProblem(said(failure));
    }

    setBusy(false);
  }

  function rename(event: FormEvent) {
    event.preventDefault();
    void apply({ title: title.trim() });
  }

  const row = (icon: IconName, label: string, press: () => void) => (
    <button type="button" className="row" disabled={busy} onClick={press}>
      <Lead icon={icon} />
      <span className="t">{label}</span>
    </button>
  );

  return (
    <Sheet label="Chat menu" onClose={onClose}>
      {step === 'rows' && (
        <>
          <div className="list">
            <a className="row" href={`#/chat/${chat.id}/files`}>
              <Lead icon="folder" />
              <span>
                <span className="t">Files</span>
                <span className="small">{files === null ? 'made here, or sent by you' : files === 0 ? 'none in this chat' : `${files} in this chat`}</span>
              </span>
            </a>
            {row('pen', 'Rename', () => setStep('rename'))}
            {row('sliders', 'Model and reasoning', onModel)}
            <a className="row" href={`#/skills?chat=${chat.id}${chat.spaceId ? `&space=${chat.spaceId}` : ''}`}>
              <Lead icon="wrench" />
              <span>
                <span className="t">Skills and tools</span>
                <span className="small">what this chat can use</span>
              </span>
            </a>
            <button type="button" className="row" disabled={busy} onClick={() => void makeRoom()}>
              <Lead icon="layers" />
              <span>
                <span className="t">Make room in the context</span>
                {full !== null && <span className="small">{`${full}% of ${room(context!.window)} used`}</span>}
              </span>
            </button>
            {/* Shut a moment later: a link taken away while it is pressed saves nothing. */}
            <a className="row" href={exportUrl(chat.id)} download={`${chat.title ?? 'chat'}.md`} onClick={() => setTimeout(onClose)}>
              <Lead icon="save" />
              <span className="t">Export</span>
            </a>
            {chat.archivedAt
              ? row('box', 'Unarchive', () => void apply({ archived: false }))
              : row(
                  'box',
                  'Archive',
                  () =>
                    void attempt(async () => {
                      await change(chat.id, { archived: true });
                      onGone();
                    }),
                )}
          </div>
          {made && (
            <p className="note" role="status">
              {made}
            </p>
          )}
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

// The terminal's words for the same.
const summarized = (done: Compacted) =>
  done.compacted
    ? `Summarized ${done.turns} earlier ${done.turns === 1 ? 'turn' : 'turns'}: about ${done.tokensBefore} tokens down to ${done.tokensAfter}.`
    : 'There is nothing to summarize yet.';
