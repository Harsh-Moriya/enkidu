import { useEffect, useState, type FormEvent } from 'react';
import { providers, removeKey, setKey, type Provider } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { keyWords } from './providerFields';
import { Sheet } from './Sheet';

/** The key of one provider: stored and removed, never shown. */
export function ProviderPage({ name }: { name: string }) {
  const [provider, setProvider] = useState<Provider | null>(null);
  const [key, setTyped] = useState('');
  const [removing, setRemoving] = useState(false);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  useEffect(
    () =>
      void providers().then(
        known => setProvider(known.find(one => one.name === name) ?? null),
        failure => setProblem(saidOfPasskey(failure)),
      ),
    [name],
  );

  async function attempt(request: () => Promise<Provider>, words: string) {
    setBusy(true);
    setDone('');
    setProblem('');
    setRemoving(false);
    try {
      setProvider(await confirmed(request));
      setTyped('');
      setDone(words);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  function store(event: FormEvent) {
    event.preventDefault();
    void attempt(() => setKey(name, key.trim()), 'Stored the key.');
  }

  return (
    <>
      <PageBar title={name} sub={provider ? keyWords(provider) : undefined} backTo="/models" />
      <div className="scroll">
        <div className="narrow">
          {provider && !provider.keyName && <p className="note">{name} is used without a key.</p>}
          {provider?.keySource === 'environment' && (
            <p className="note">
              The key comes from the environment variable {provider.keyName} of the service. Change it where it is set, and restart the service.
            </p>
          )}
          {provider?.keyName && provider.keySource !== 'environment' && (
            <>
              <p className="note">The key is stored on the server and is never shown again.</p>
              <form className="asked" onSubmit={store}>
                <Field label="API key" id="key">
                  <input id="key" className="input" type="password" required autoComplete="off" value={key} onChange={event => setTyped(event.target.value)} />
                </Field>
                <button className="btn go" disabled={busy}>
                  Store the key
                </button>
              </form>
              {provider.keySource === 'file' && (
                <button type="button" className="btn bad" disabled={busy} onClick={() => setRemoving(true)}>
                  Remove the key
                </button>
              )}
            </>
          )}
          {provider?.untried && <p className="note">Enkidu has not yet been tried against this provider itself.</p>}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {removing && (
            <Sheet label="Remove the key" onClose={() => setRemoving(false)}>
              <p>Remove the key of {name}? Its models cannot be used without it.</p>
              <div className="acts">
                <button type="button" className="btn bad" onClick={() => void attempt(() => removeKey(name), 'Removed the key.')}>
                  Remove it
                </button>
                <button type="button" className="btn" onClick={() => setRemoving(false)}>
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
