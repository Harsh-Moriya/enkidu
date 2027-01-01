import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import {
  chooseNotify, pairNotify, pairTelegram, setNotifyToken, setToken, telegram, telegramNotify, testNotify, turnNotifyOff,
  turnTelegramOff, type TelegramNotifyStatus, type TelegramStatus,
} from './api';
import { Field } from './Field';
import { when } from './names';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { Sheet } from './Sheet';
import { Switch } from './Switch';

/** The Telegram bot: its token, the chat it is paired with and turning it off. */
export function Telegram({ wide }: { wide: boolean }) {
  return (
    <Bot<TelegramStatus>
      wide={wide}
      title="Telegram"
      load={telegram}
      store={setToken}
      pair={pairTelegram}
      turnOff={turnTelegramOff}
      chat="Chat"
      paired="paired"
      off="Off. Make a bot with @BotFather in Telegram and store its token here."
      offAsk="Turn Telegram off? The token is removed and the chat unpaired."
      offLabel="Turn Telegram off"
      offDone="Telegram is off."
    />
  );
}

/** The second bot, which only sends: what it sends, and the same token and pairing. */
export function TelegramNotify({ wide }: { wide: boolean }) {
  return (
    <Bot<TelegramNotifyStatus>
      wide={wide}
      title="Telegram notifications"
      load={telegramNotify}
      store={setNotifyToken}
      pair={pairNotify}
      turnOff={turnNotifyOff}
      chat="To"
      paired="your private chat"
      off="Off. Make a second bot with @BotFather in Telegram and store its token here."
      offAsk="Turn these notifications off? The token is removed and the chat unpaired."
      offLabel="Turn off"
      offDone="Notifications on Telegram are off."
    >
      {(status, attempt, busy) =>
        status.paired && (
          <>
            <div className="list">
              <Switch
                label="When you ask for it"
                hint="such as “message me when it is done”"
                on={status.whenAsked}
                onChange={whenAsked => void attempt(() => chooseNotify({ whenAsked }), '')}
              />
              <Switch
                label="Task reports"
                hint="the chat bot then leaves them out"
                on={status.reports}
                onChange={reports => void attempt(() => chooseNotify({ reports }), '')}
              />
              <Switch
                label="Approvals and questions"
                hint="as a link to the app"
                on={status.approvals}
                onChange={approvals => void attempt(() => chooseNotify({ approvals }), '')}
              />
            </div>
            <p className="note">It never reads what you write there. The Telegram chat, which does, is set up apart from this.</p>
            <button type="button" className="btn" disabled={busy} onClick={() => void attempt(testNotify, 'Sent a test message.')}>
              Send a test message
            </button>
          </>
        )
      }
    </Bot>
  );
}

type Attempt<S> = (request: () => Promise<S>, words: string) => Promise<void>;

function Bot<S extends TelegramStatus>(props: {
  wide: boolean;
  title: string;
  load: () => Promise<S>;
  store: (token: string) => Promise<S>;
  pair: () => Promise<S>;
  turnOff: () => Promise<S>;
  /** What the paired chat is called among the facts, and what is said of it once paired. */
  chat: string;
  paired: string;
  off: string;
  offAsk: string;
  offLabel: string;
  offDone: string;
  children?: (status: S, attempt: Attempt<S>, busy: boolean) => ReactNode;
}) {
  const { load } = props;
  const [status, setStatus] = useState<S | null>(null);
  const [token, setTyped] = useState('');
  const [turningOff, setTurningOff] = useState(false);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  useEffect(() => void load().then(setStatus, failure => setProblem(saidOfPasskey(failure))), [load]);
  // While a code waits to be sent to the bot, the screen says when it has been.
  const waiting = !!status?.pairing;
  useEffect(() => {
    if (!waiting) {
      return;
    }

    const again = setInterval(() => void load().then(setStatus, () => {}), 3000);
    return () => clearInterval(again);
  }, [waiting, load]);

  const attempt: Attempt<S> = async (request, words) => {
    setBusy(true);
    setDone('');
    setProblem('');
    setTurningOff(false);
    try {
      setStatus(await confirmed(request));
      setTyped('');
      setDone(words);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  };

  function store(event: FormEvent) {
    event.preventDefault();
    void attempt(() => props.store(token.trim()), 'Stored the token.');
  }

  return (
    <>
      <PageBar title={props.title} sub={status?.bot ? `@${status.bot}` : undefined} backTo={props.wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {status?.configured && (
            <dl className="card facts">
              <div>
                <dt>Bot</dt>
                <dd>{status.bot ? `@${status.bot}` : 'not reached yet'}</dd>
              </div>
              <div>
                <dt>{props.chat}</dt>
                <dd>{status.paired ? props.paired : 'not paired'}</dd>
              </div>
            </dl>
          )}
          {status && !status.configured && <p className="note">{props.off}</p>}
          {status?.problem && <p className="problem">{status.problem}</p>}
          {status?.pairing && (
            <div className="card">
              <p>
                Send <code>/pair {status.pairing.code}</code> to the bot from your private chat, before {when(status.pairing.expiresAt)}.
              </p>
            </div>
          )}
          {status && props.children?.(status, attempt, busy)}
          {status?.configured && (
            <button type="button" className="btn" disabled={busy} onClick={() => void attempt(props.pair, '')}>
              {status.paired ? 'Pair another chat' : 'Pair a chat'}
            </button>
          )}
          {status?.source === 'environment' && (
            <p className="note">
              The token comes from an environment variable of the service. Change it where it is set, and restart the service.
            </p>
          )}
          {status && status.source !== 'environment' && (
            <form className="asked" onSubmit={store}>
              <Field label={status.configured ? 'New bot token' : 'Bot token'} id="token">
                <input id="token" className="input" type="password" required autoComplete="off" value={token} onChange={event => setTyped(event.target.value)} />
              </Field>
              <button className="btn go" disabled={busy}>
                Store the token
              </button>
            </form>
          )}
          {status?.source === 'file' && (
            <button type="button" className="btn bad" disabled={busy} onClick={() => setTurningOff(true)}>
              {props.offLabel}
            </button>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {turningOff && (
            <Sheet label={props.offLabel} onClose={() => setTurningOff(false)}>
              <p>{props.offAsk}</p>
              <div className="acts">
                <button type="button" className="btn bad" onClick={() => void attempt(props.turnOff, props.offDone)}>
                  Turn it off
                </button>
                <button type="button" className="btn" onClick={() => setTurningOff(false)}>
                  Keep
                </button>
              </div>
            </Sheet>
          )}
        </div>
      </div>
    </>
  );
}
