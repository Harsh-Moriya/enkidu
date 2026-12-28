import { useState, type FormEvent, type ReactNode } from 'react';
import { answer, askUser, type Answer, type ApprovalRequest } from './api';
import { confirmed, saidOfPasskey } from './passkey';

/** A call waiting for a yes, or a question waiting for words. */
export function Question({
  conversationId,
  request,
  from,
  until,
  more,
  onAnswered,
}: {
  conversationId: string;
  request: ApprovalRequest;
  /** Who asks, when that is not plain from where this is shown. */
  from?: string | null;
  /** When it is declined if nobody answers. */
  until?: string | null;
  more?: ReactNode;
  onAnswered?: () => void;
}) {
  const [words, setWords] = useState('');
  const [sent, setSent] = useState(false);
  const [problem, setProblem] = useState('');
  const inWords = request.tool === askUser;

  async function give(choice: Answer, text?: string) {
    setSent(true);
    setProblem('');
    try {
      await confirmed(() => answer(conversationId, request.approvalId, choice, text));
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setSent(false);
    }

    onAnswered?.();
  }

  function reply(event: FormEvent) {
    event.preventDefault();
    void give('reply', words.trim());
  }

  return (
    <section className="card wait" aria-label={inWords ? 'Question' : 'Approval'}>
      <div className="label">
        <span>{inWords ? 'Question' : 'Approve'}</span>
        <span>{[from ?? request.agent, until].filter(Boolean).join(' · ')}</span>
      </div>
      {inWords ? (
        <form className="asked" onSubmit={reply}>
          <p>{request.summary}</p>
          <input className="input" aria-label="Your answer" placeholder="Your answer" required value={words} onChange={event => setWords(event.target.value)} />
          <div className="acts">
            <button className="btn go" disabled={sent || !words.trim()}>
              Send answer
            </button>
            <button type="button" className="btn" disabled={sent} onClick={() => void give('no')}>
              Leave unanswered
            </button>
            {more}
          </div>
        </form>
      ) : (
        <>
          <pre>{request.summary}</pre>
          <div className="acts">
            <button type="button" className="btn go" disabled={sent} onClick={() => void give('yes')}>
              Yes
            </button>
            <button type="button" className="btn" disabled={sent} onClick={() => void give('no')}>
              No
            </button>
            {more}
          </div>
          {request.canGrant && (
            <button type="button" className="link" disabled={sent} onClick={() => void give('yes_for_chat')}>
              Yes, and do not ask again in this chat
            </button>
          )}
        </>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
    </section>
  );
}
