import { useEffect, useState } from 'react';
import { removeEntry, said, vaultEntries, type VaultEntry } from './api';
import { Confirm } from './Confirm';
import { Icon } from './Icon';
import { PageBar } from './PageBar';
import { confirmed } from './passkey';
import { go, told } from './route';
import { useMenu } from './useMenu';

/** The sign-ins agents can use without reading their passwords. */
export function Vault({ wide }: { wide: boolean }) {
  const [entries, setEntries] = useState<VaultEntry[] | null>(null);
  const [done, setDone] = useState(told);
  const [problem, setProblem] = useState('');
  // Counts what was removed from here, after which the list is read again.
  const [removed, setRemoved] = useState(0);
  const [removing, setRemoving] = useState<string | null>(null);
  useEffect(() => void vaultEntries().then(setEntries, failure => setProblem(said(failure))), [removed]);
  const menu = useMenu<VaultEntry>('Sign-in', entry => [
    { label: 'Open', icon: 'next', press: () => go(`/vaultentry/${entry.name}`) },
    { label: 'Remove', icon: 'bin', bad: true, press: () => setRemoving(entry.name) },
  ]);

  return (
    <>
      <PageBar title="Vault" sub="sign-ins the model never reads" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          <button type="button" className="btn go" onClick={() => go('/vaultform')}>
            Add a sign-in
          </button>
          {entries && entries.length > 0 && (
            <div className="list">
              {entries.map(entry => (
                <a key={entry.name} className="row holdable" href={`#/vaultentry/${entry.name}`} onContextMenu={menu.hold(entry)}>
                  <span>
                    <span className="t">{entry.name}</span>
                    <span className="small">
                      {entry.site} · {entry.username}
                    </span>
                  </span>
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {entries?.length === 0 && <p className="note">No sign-ins are stored.</p>}
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {removing && (
            <Confirm
              label="Remove the sign-in"
              question={`Remove ${removing}? Agents can no longer sign in with it.`}
              yes="Remove it"
              action={async () => {
                await confirmed(() => removeEntry(removing));
                setDone('Removed the sign-in.');
                setRemoved(count => count + 1);
              }}
              onClose={() => setRemoving(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
