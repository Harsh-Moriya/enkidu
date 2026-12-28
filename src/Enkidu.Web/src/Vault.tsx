import { useEffect, useState } from 'react';
import { said, vaultEntries, type VaultEntry } from './api';
import { Icon } from './Icon';
import { PageBar } from './PageBar';
import { go, told } from './route';

/** The sign-ins agents can use without reading their passwords. */
export function Vault({ wide }: { wide: boolean }) {
  const [entries, setEntries] = useState<VaultEntry[] | null>(null);
  const [done] = useState(told);
  const [problem, setProblem] = useState('');
  useEffect(() => void vaultEntries().then(setEntries, failure => setProblem(said(failure))), []);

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
                <a key={entry.name} className="row" href={`#/vaultentry/${entry.name}`}>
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
        </div>
      </div>
    </>
  );
}
