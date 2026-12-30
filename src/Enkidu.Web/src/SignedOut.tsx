import { useEffect, useState, type FormEvent, type InputHTMLAttributes } from 'react';
import { computerName, pair, pairWithPassphrase, saidOfPasskey, signIn, signInWithPassphrase } from './passkey';
import { useMedia } from './route';
import { Sign } from './Sign';

// Remembered so that a device that was added is asked to sign in, and a new one for its code.
const added = 'added';

const passkeys = !!window.PublicKeyCredential?.parseCreationOptionsFromJSON;

export function SignedOut({ onSignedIn }: { onSignedIn: () => void }) {
  const wide = useMedia('(min-width: 900px)');
  const [adding, setAdding] = useState(localStorage.getItem(added) === null);
  // The computer this browser has a passphrase as; undefined until the service is asked.
  const [computer, setComputer] = useState<string | null | undefined>(undefined);
  // Whether a passphrase is typed rather than a passkey used; undefined is whichever fits the browser.
  const [chosen, setChosen] = useState<boolean | undefined>(undefined);
  const [code, setCode] = useState('');
  const [name, setName] = useState<string>();
  const [passphrase, setPassphrase] = useState('');
  const [again, setAgain] = useState('');
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(
    () =>
      void computerName().then(
        found => {
          setComputer(found);
          if (found) {
            setAdding(false);
          }
        },
        () => setComputer(null),
      ),
    [],
  );

  if (computer === undefined) {
    return null;
  }

  const words = !passkeys || (chosen ?? (!adding && computer !== null));
  const what = wide ? 'computer' : 'phone';
  const called = name ?? (wide ? 'My computer' : 'My phone');

  async function run(act: () => Promise<unknown>) {
    setBusy(true);
    setProblem('');
    try {
      await act();
      localStorage.setItem(added, 'yes');
      onSignedIn();
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    if (adding && words && passphrase !== again) {
      setProblem('The two passphrases are not the same.');
      return;
    }

    void run(() => {
      if (words) {
        return adding ? pairWithPassphrase(code, called, passphrase) : signInWithPassphrase(passphrase);
      }

      return adding ? pair(code, called) : signIn();
    });
  }

  function show(add: boolean, passphraseInstead?: boolean) {
    setAdding(add);
    setChosen(passphraseInstead);
    setProblem('');
  }

  if (!passkeys && !adding && computer === null) {
    return (
      <main className="center">
        <Logo />
        <h1>Enkidu</h1>
        <p>This browser cannot use passkeys. Add it with a code and a passphrase, or open this page in an up-to-date browser.</p>
        <button type="button" className="btn go" onClick={() => show(true)}>
          Add it with a code
        </button>
      </main>
    );
  }

  const secret = (label: string, value: string, set: (value: string) => void, kind: InputHTMLAttributes<HTMLInputElement>) => (
    <input className="input" type="password" aria-label={label} placeholder={label} required value={value} onChange={event => set(event.target.value)} {...kind} />
  );

  return (
    <main className="center">
      <Logo />
      <h1>{adding ? `Add this ${what}` : words && computer ? computer : 'Enkidu'}</h1>
      <form onSubmit={submit}>
        {adding && (
          <>
            <p>
              On your server, run <code>enkidu web pair</code> and type the code it shows.
            </p>
            <input
              className="input code-in"
              aria-label="Pairing code"
              placeholder="XXXX-XXXX"
              autoCapitalize="characters"
              autoComplete="off"
              autoCorrect="off"
              spellCheck={false}
              maxLength={12}
              required
              value={code}
              onChange={event => setCode(event.target.value.toUpperCase())}
            />
            <input
              className="input"
              aria-label={`Name this ${what}`}
              maxLength={40}
              value={called}
              onChange={event => setName(event.target.value)}
            />
          </>
        )}
        {!adding && words && <p>Your passphrase for this computer.</p>}
        {words &&
          secret('Passphrase', passphrase, setPassphrase, {
            autoComplete: adding ? 'new-password' : 'current-password',
            minLength: adding ? 12 : undefined,
            maxLength: 200,
          })}
        {adding && words && secret('The passphrase again', again, setAgain, { autoComplete: 'new-password', maxLength: 200 })}
        <button className="btn go" disabled={busy}>
          {words ? (adding ? 'Add with this passphrase' : 'Sign in') : adding ? 'Continue with passkey' : 'Sign in with passkey'}
        </button>
        {/* A phone has its fingerprint; the passphrase is for a computer with no reader. */}
        {adding && passkeys && (wide || words) && (
          <button type="button" className="btn" onClick={() => show(true, !words)}>
            {words ? 'Use a passkey instead' : 'Set a passphrase instead'}
          </button>
        )}
      </form>
      <p className="problem" role="alert">
        {problem}
      </p>
      {adding && <p className="small">The code works once and for 10 minutes.</p>}
      {!adding && words && passkeys && (
        <button className="link" type="button" onClick={() => show(false, false)}>
          Sign in with a passkey instead
        </button>
      )}
      <button className="link" type="button" onClick={() => show(!adding)}>
        {adding ? 'Already added? Sign in' : `Add this ${what} with a code`}
      </button>
    </main>
  );
}

function Logo() {
  return (
    <div className="logo">
      <Sign />
    </div>
  );
}
