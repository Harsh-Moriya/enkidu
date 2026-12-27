import { useCallback, useEffect, useState } from 'react';
import { signedOut, status as readStatus, type Status } from './api';
import { said } from './passkey';
import { SignedIn } from './SignedIn';
import { SignedOut } from './SignedOut';

type State = { kind: 'loading' } | { kind: 'out' } | { kind: 'in'; status: Status } | { kind: 'unreachable'; why: string };

export function App() {
  const [state, setState] = useState<State>({ kind: 'loading' });

  const load = useCallback(async () => {
    try {
      const status = await readStatus();
      setState(status === null ? { kind: 'out' } : { kind: 'in', status });
    } catch (failure) {
      setState({ kind: 'unreachable', why: said(failure) });
    }
  }, []);

  useEffect(() => void load(), [load]);
  useEffect(() => {
    const out = () => setState({ kind: 'out' });
    addEventListener(signedOut, out);
    return () => removeEventListener(signedOut, out);
  }, []);

  switch (state.kind) {
    case 'loading':
      return null;
    case 'out':
      return <SignedOut onSignedIn={() => void load()} />;
    case 'in':
      return <SignedIn status={state.status} onSignedOut={() => setState({ kind: 'out' })} />;
    case 'unreachable':
      return (
        <main className="center">
          <p>{state.why}</p>
          <button type="button" className="btn go" onClick={() => void load()}>
            Try again
          </button>
        </main>
      );
  }
}
