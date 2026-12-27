import { useState, type FormEvent } from 'react';
import { pair, saidOfPasskey, signIn } from './passkey';
import { Sign } from './Sign';

// Remembered so that a device that was added is asked to sign in, and a new one for its code.
const added = 'added';

export function SignedOut({ onSignedIn }: { onSignedIn: () => void }) {
  const [adding, setAdding] = useState(localStorage.getItem(added) === null);
  const [code, setCode] = useState('');
  const [name, setName] = useState('My phone');
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);

  async function run(act: () => Promise<void>) {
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
    void run(adding ? () => pair(code, name) : signIn);
  }

  function swap() {
    setAdding(!adding);
    setProblem('');
  }

  if (!window.PublicKeyCredential?.parseCreationOptionsFromJSON) {
    return (
      <main className="center">
        <Logo />
        <h1>Enkidu</h1>
        <p>This browser cannot use passkeys. Open this page in an up-to-date Chrome, Edge, Firefox or Safari.</p>
      </main>
    );
  }

  return (
    <main className="center">
      <Logo />
      <h1>{adding ? 'Add this phone' : 'Enkidu'}</h1>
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
              aria-label="Name this phone"
              maxLength={40}
              value={name}
              onChange={event => setName(event.target.value)}
            />
          </>
        )}
        <button className="btn go" disabled={busy}>
          {adding ? 'Continue with fingerprint' : 'Sign in with fingerprint'}
        </button>
      </form>
      <p className="problem" role="alert">
        {problem}
      </p>
      {adding && <p className="small">The code works once and for 10 minutes.</p>}
      <button className="link" type="button" onClick={swap}>
        {adding ? 'Already added? Sign in' : 'Add this phone with a code'}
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
