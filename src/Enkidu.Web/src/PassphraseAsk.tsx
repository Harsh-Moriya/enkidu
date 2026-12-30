import { useEffect, useState, type FormEvent } from 'react';
import { Refusal, said } from './api';
import { Field } from './Field';
import { askPassphraseWith, confirmWithPassphrase } from './passkey';
import { Sheet } from './Sheet';

interface Waiting {
  done: () => void;
  given: (why: Refusal) => void;
}

/** The box a computer's passphrase is typed in to confirm, where a phone would show its fingerprint prompt. */
export function PassphraseAsk() {
  const [waiting, setWaiting] = useState<Waiting | null>(null);
  const [passphrase, setPassphrase] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  useEffect(
    () =>
      askPassphraseWith(
        () =>
          new Promise((done, given) => {
            setPassphrase('');
            setProblem('');
            setBusy(false);
            setWaiting({ done, given });
          }),
      ),
    [],
  );

  if (!waiting) {
    return null;
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      await confirmWithPassphrase(passphrase);
      setWaiting(null);
      waiting!.done();
    } catch (failure) {
      setProblem(said(failure));
      setBusy(false);
    }
  }

  function close() {
    setWaiting(null);
    waiting!.given(new Refusal('Not confirmed.'));
  }

  return (
    <Sheet label="Confirm it is you" onClose={close}>
      <h2 className="group">Confirm it is you</h2>
      <form className="asked" onSubmit={submit}>
        <Field label="Your passphrase for this computer" id="passphrase">
          <input
            id="passphrase"
            className="input"
            type="password"
            autoComplete="current-password"
            autoFocus
            required
            value={passphrase}
            onChange={event => setPassphrase(event.target.value)}
          />
        </Field>
        <button className="btn go" disabled={busy}>
          Confirm
        </button>
        <p className="problem" role="alert">
          {problem}
        </p>
      </form>
    </Sheet>
  );
}
