import { useState, type FormEvent, type ReactNode } from 'react';
import { answer, askUser, type Answer, type ApprovalRequest } from './api';
import { wordsFor } from './asked';
import { Icon } from './Icon';
import { Markdown } from './Markdown';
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
  const sends = /__(send_message|reply|forward)$/.test(request.tool);
  const choices = inWords ? request.choices : null;
  const [chosen, setChosen] = useState<string[]>([]);
  // Words of one's own are an option too, which opens a field; without options the field is all there is.
  const [own, setOwn] = useState(false);
  const writes = own || !choices;
  const given = wordsFor(chosen, writes ? words : '');

  function choose(label: string) {
    if (choices!.several) {
      setChosen(now => choices!.options.map(option => option.label).filter(one => (one === label) !== now.includes(one)));
    } else {
      setChosen([label]);
      setOwn(false);
    }
  }

  function chooseOwn() {
    setOwn(choices!.several ? !own : true);
    if (!choices!.several) {
      setChosen([]);
    }
  }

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
    void give('reply', given);
  }

  return (
    <section className="card wait" aria-label={inWords ? 'Question' : 'Approval'}>
      <div className="label">
        <span>{inWords ? 'Question' : 'Approve'}</span>
        <span>{[from ?? request.agent, until].filter(Boolean).join(' · ')}</span>
      </div>
      {inWords ? (
        <form className="asked" onSubmit={reply}>
          <div className={choices ? 'it chooses' : 'it'}>
            <Markdown text={request.summary} />
          </div>
          {choices && (
            <>
              {choices.several && <p className="small">Choose any</p>}
              {choices.options.map(option => (
                <Option
                  key={option.label}
                  label={option.label}
                  detail={option.detail}
                  several={choices.several}
                  on={chosen.includes(option.label)}
                  onClick={() => choose(option.label)}
                />
              ))}
              <Option label="Something else" detail="write it yourself" several={choices.several} on={own} onClick={chooseOwn} />
            </>
          )}
          {writes && (
            <input
              className="input"
              aria-label="Your answer"
              placeholder="Your answer"
              autoFocus={own}
              value={words}
              onChange={event => setWords(event.target.value)}
            />
          )}
          <div className="acts">
            <button className="btn go" disabled={sent || !given || (own && !words.trim())}>
              Answer
            </button>
            <button type="button" className="btn" disabled={sent} onClick={() => void give('no')}>
              Skip
            </button>
            {more}
          </div>
        </form>
      ) : (
        <>
          <pre>{request.summary}</pre>
          <div className="acts">
            <button type="button" className="btn go" disabled={sent} onClick={() => void give('yes')}>
              {sends ? 'Send it' : 'Yes'}
            </button>
            <button type="button" className="btn" disabled={sent} onClick={() => void give('no')}>
              {sends ? 'Do not send' : 'No'}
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

function Option({
  label,
  detail,
  several,
  on,
  onClick,
}: {
  label: string;
  detail: string | null;
  several: boolean;
  on: boolean;
  onClick: () => void;
}) {
  return (
    <button type="button" className={several ? 'opt many' : 'opt'} role={several ? 'checkbox' : 'radio'} aria-checked={on} onClick={onClick}>
      <i>{on && several && <Icon name="check" />}</i>
      <span>
        <b>{label}</b>
        {detail && <span className="small">{detail}</span>}
      </span>
    </button>
  );
}
