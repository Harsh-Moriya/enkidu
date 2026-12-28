import { useEffect, useState } from 'react';
import { removeEntry, vaultEntries, type VaultEntry } from './api';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { go, goInstead, told } from './route';
import { Sheet } from './Sheet';

/** One sign-in: what it is for, and replacing or removing it. */
export function VaultEntryPage({ name }: { name: string }) {
  const [entry, setEntry] = useState<VaultEntry | null>(null);
  const [done] = useState(told);
  const [removing, setRemoving] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  useEffect(
    () =>
      void vaultEntries().then(
        entries => setEntry(entries.find(one => one.name === name) ?? null),
        failure => setProblem(saidOfPasskey(failure)),
      ),
    [name],
  );

  async function remove() {
    setBusy(true);
    setProblem('');
    setRemoving(false);
    try {
      await confirmed(() => removeEntry(name));
      goInstead('/vault', 'Removed the sign-in.');
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  return (
    <>
      <PageBar title={name} sub="sign-in" backTo="/vault" />
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {entry && (
            <>
              <dl className="card facts">
                <div>
                  <dt>Site</dt>
                  <dd>{entry.site}</dd>
                </div>
                <div>
                  <dt>Username</dt>
                  <dd>{entry.username}</dd>
                </div>
                <div>
                  <dt>Password</dt>
                  <dd>never shown</dd>
                </div>
              </dl>
              <div className="choices">
                <button type="button" className="btn" onClick={() => go(`/vaultform/${name}`)}>
                  Replace
                </button>
                <button type="button" className="btn bad" disabled={busy} onClick={() => setRemoving(true)}>
                  Remove
                </button>
              </div>
            </>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {removing && (
            <Sheet label="Remove the sign-in" onClose={() => setRemoving(false)}>
              <p>Remove {name}? Agents can no longer sign in with it.</p>
              <div className="acts">
                <button type="button" className="btn bad" onClick={() => void remove()}>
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
