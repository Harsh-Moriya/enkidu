import { useEffect, useState, type FormEvent } from 'react';
import { pairTelegram, setToken, telegram, turnTelegramOff, type TelegramStatus } from './api';
import { Field } from './Field';
import { when } from './names';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { Sheet } from './Sheet';

/** The Telegram bot: its token, the chat it is paired with and turning it off. */
export function Telegram({ wide }: { wide: boolean }) {
  const [status, setStatus] = useState<TelegramStatus | null>(null);
  const [token, setTyped] = useState('');
  const [turningOff, setTurningOff] = useState(false);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  useEffect(() => void telegram().then(setStatus, failure => setProblem(saidOfPasskey(failure))), []);
  // While a code waits to be sent to the bot, the screen says when it has been.
  const waiting = !!status?.pairing;
  useEffect(() => {
    if (!waiting) {
      return;
    }

    const again = setInterval(() => void telegram().then(setStatus, () => {}), 3000);
    return () => clearInterval(again);
  }, [waiting]);

  async function attempt(request: () => Promise<TelegramStatus>, words: string) {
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
  }

  function store(event: FormEvent) {
    event.preventDefault();
    void attempt(() => setToken(token.trim()), 'Stored the token.');
  }

  return (
    <>
      <PageBar title="Telegram" sub={status?.bot ? `@${status.bot}` : undefined} backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {status?.configured && (
            <dl className="card facts">
              <div>
                <dt>Bot</dt>
                <dd>{status.bot ? `@${status.bot}` : 'not reached yet'}</dd>
              </div>
              <div>
                <dt>Chat</dt>
                <dd>{status.paired ? 'paired' : 'not paired'}</dd>
              </div>
            </dl>
          )}
          {status && !status.configured && <p className="note">Off. Make a bot with @BotFather in Telegram and store its token here.</p>}
          {status?.problem && <p className="problem">{status.problem}</p>}
          {status?.pairing && (
            <div className="card">
              <p>
                Send <code>/pair {status.pairing.code}</code> to the bot from your private chat, before {when(status.pairing.expiresAt)}.
              </p>
            </div>
          )}
          {status?.configured && (
            <button type="button" className="btn" disabled={busy} onClick={() => void attempt(pairTelegram, '')}>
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
              Turn Telegram off
            </button>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {turningOff && (
            <Sheet label="Turn Telegram off" onClose={() => setTurningOff(false)}>
              <p>Turn Telegram off? The token is removed and the chat unpaired.</p>
              <div className="acts">
                <button type="button" className="btn bad" onClick={() => void attempt(turnTelegramOff, 'Telegram is off.')}>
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
