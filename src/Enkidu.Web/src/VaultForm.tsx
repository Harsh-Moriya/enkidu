import { useEffect, useState, type FormEvent } from 'react';
import { storeEntry, vaultEntries } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { goInstead } from './route';

/** A new sign-in, or one given anew: the password is always typed, so that the site it is for cannot be changed without it. */
export function VaultForm({ name }: { name: string | null }) {
  const [form, setForm] = useState({ name: name ?? '', site: 'https://', username: '', password: '' });
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  useEffect(() => {
    if (name) {
      void vaultEntries().then(
        entries => {
          const entry = entries.find(one => one.name === name);
          if (entry) {
            setForm(now => ({ ...now, site: entry.site, username: entry.username }));
          }
        },
        failure => setProblem(saidOfPasskey(failure)),
      );
    }
  }, [name]);

  const field = (of: keyof typeof form, label: string, more: React.InputHTMLAttributes<HTMLInputElement>) => (
    <Field label={label} id={of}>
      <input
        id={of}
        className="input"
        required
        autoCapitalize="off"
        value={form[of]}
        onChange={event => {
          const { value } = event.target;
          setForm(now => ({ ...now, [of]: value }));
        }}
        {...more}
      />
    </Field>
  );

  async function store(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      await confirmed(() => storeEntry(form));
      goInstead(`/vaultentry/${form.name}`, 'Stored the sign-in.');
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  return (
    <>
      <PageBar title={name ?? 'New sign-in'} sub={name ? 'replace' : undefined} backTo="/vault" />
      <div className="scroll">
        <div className="narrow">
          <form className="asked" onSubmit={store}>
            {!name && field('name', 'Name', { pattern: '[a-z0-9]+(-[a-z0-9]+)*', title: 'Lowercase letters, digits and hyphens', maxLength: 64 })}
            {field('site', 'Site', { type: 'url' })}
            {field('username', 'Username', { autoComplete: 'off' })}
            {field('password', 'Password', { type: 'password', autoComplete: 'new-password' })}
            <button className="btn go" disabled={busy}>
              Store
            </button>
          </form>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
