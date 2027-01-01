import { useEffect, useState, type FormEvent } from 'react';
import {
  removeServer,
  said,
  saveServer,
  serverDetails,
  signInToServer,
  signOutOfServer,
  tryServer,
  type Named,
  type SecretState,
  type ServerDetails,
} from './api';
import { emptyServer, entryOf, fieldsOf, secretsNamed, type ServerEntry, type ServerFields } from './connectionFields';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { RemoveButton } from './RemoveButton';
import { goInstead, told } from './route';
import { SecretFields, typedSecrets } from './SecretFields';
import { Select } from './Select';
import { Switch } from './Switch';
import { placeQuery } from './placeQuery';

/** An MCP server: a new one when there is no name. */
export function Connection({ name, space, spaces }: { name: string | null; space: string | null; spaces: Named[] }) {
  const [fields, setFields] = useState<ServerFields | null>(name ? null : emptyServer);
  const [saved, setSaved] = useState('');
  const [called, setCalled] = useState(name ?? '');
  const [where, setWhere] = useState(space ?? '');
  const [states, setStates] = useState<SecretState[]>([]);
  const [signIn, setSignIn] = useState<ServerDetails['signIn']>(null);
  const [values, setValues] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(told);
  const [problem, setProblem] = useState('');

  function show({ entry, secrets, signIn }: ServerDetails) {
    const read = fieldsOf(entry);
    setFields(read);
    setSaved(JSON.stringify(read));
    setStates(secrets);
    setSignIn(signIn);
    setValues({});
  }

  useEffect(() => {
    if (name) {
      serverDetails(name, space).then(show, failure => setProblem(said(failure)));
    }
  }, [name, space]);

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      await action();
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  const secretNames = fields ? secretsNamed(fields) : [];
  const changed = !!fields && (!name || JSON.stringify(fields) !== saved || Object.keys(typedSecrets(secretNames, values)).length > 0);

  function save(event: FormEvent) {
    event.preventDefault();
    let entry: ServerEntry;
    try {
      entry = entryOf(fields!);
    } catch (failure) {
      setProblem((failure as Error).message);
      return;
    }

    const server = called.trim();
    void attempt(async () => {
      const details = await confirmed(() =>
        saveServer(server, where || null, { entry, secrets: typedSecrets(secretNames, values), create: !name }),
      );
      if (name) {
        show(details);
        setDone('Saved.');
      } else {
        goInstead(`/connection/${server}${placeQuery(where)}`, 'Saved.');
      }
    });
  }

  const tryIt = () =>
    attempt(async () => {
      const { tools, error } = await confirmed(() => tryServer(name!, space));
      if (error) {
        setProblem(error);
      } else {
        setDone(tools.length === 0 ? 'It answered, and has no tools.' : `It answered. Its tools: ${tools.join(', ')}`);
      }
    });

  // The browser leaves for the other service's page, and is sent back once the user has signed in there.
  const startSignIn = () =>
    attempt(async () => {
      const { url } = await confirmed(() => signInToServer(name!, space));
      window.location.assign(url);
    });

  const signOut = () =>
    attempt(async () => {
      await confirmed(() => signOutOfServer(name!, space));
      setSignIn('none');
      setDone('Signed out.');
    });

  const remove = () =>
    attempt(async () => {
      await confirmed(() => removeServer(name!, space));
      goInstead('/skills', `${name} was removed.`);
    });

  const set = (some: Partial<ServerFields>) => setFields({ ...fields!, ...some });
  const text = (key: 'description' | 'command' | 'url' | 'seconds', label: string, hint?: string) => (
    <Field label={label} id={key} hint={hint}>
      <input id={key} className="input" autoComplete="off" value={fields![key]} onChange={event => set({ [key]: event.target.value })} />
    </Field>
  );
  const list = (key: 'args' | 'env' | 'headers' | 'folders', label: string, hint: string) => (
    <Field label={label} id={key} hint={hint}>
      <textarea
        id={key}
        className="input code"
        rows={3}
        autoCapitalize="off"
        spellCheck={false}
        value={fields![key]}
        onChange={event => set({ [key]: event.target.value })}
      />
    </Field>
  );

  return (
    <>
      <PageBar
        title={name ?? 'Add an MCP server'}
        sub={name ? (space ? `MCP server in ${space}` : 'MCP server') : undefined}
        backTo="/skills"
      />
      <div className="scroll">
        <div className="narrow">
          {fields && (
            <form className="asked" onSubmit={save}>
              <div className="seg" role="group" aria-label="How it is reached">
                {(['program', 'address'] as const).map(kind => (
                  <button key={kind} type="button" aria-pressed={fields.kind === kind} onClick={() => set({ kind })}>
                    {kind === 'program' ? 'A program' : 'An address'}
                  </button>
                ))}
              </div>
              {!name && (
                <>
                  <Field label="Name" id="name" hint="Lowercase letters, digits and hyphens. The model calls it by this.">
                    <input id="name" className="input" autoCapitalize="off" autoComplete="off" value={called} onChange={event => setCalled(event.target.value)} />
                  </Field>
                  {spaces.length > 0 && (
                    <Field label="Works in" id="where">
                      <Select
                        id="where"
                        label="Works in"
                        value={where}
                        options={[{ value: '', title: 'Everywhere' }, ...spaces.map(one => ({ value: one.name, title: one.name }))]}
                        onChange={setWhere}
                      />
                    </Field>
                  )}
                </>
              )}
              {text('description', 'What it is for')}
              {fields.kind === 'address' ? (
                <>
                  {text('url', 'Address', 'An https address.')}
                  {list('headers', 'Headers', 'One a line, as Name: value. Write a secret as ${NAME}.')}
                </>
              ) : (
                <>
                  {text('command', 'Program', 'Such as npx or uvx.')}
                  {list('args', 'Its arguments', 'One a line.')}
                  {list('env', 'Its variables', 'One a line, as NAME=value. Write a secret as ${NAME}.')}
                  <div className="list">
                    <Switch label="May use the network" hint="when it runs confined" on={fields.network} onChange={network => set({ network })} />
                    <Switch
                      label="Signs in to sites"
                      hint="needs --isolated and --output-dir"
                      on={fields.signIn}
                      onChange={signIn => set({ signIn })}
                    />
                  </div>
                  {list('folders', 'Folders it may change', 'Full paths, one a line. Used when it runs confined.')}
                </>
              )}
              {text('seconds', 'Time limit of a call, in seconds', '60 if left empty.')}
              <SecretFields names={secretNames} states={states} values={values} onChange={setValues} />
              {changed && (
                <button className="btn go" disabled={busy}>
                  Save
                </button>
              )}
              {name && !changed && (
                <button type="button" className="btn" disabled={busy} onClick={() => void tryIt()}>
                  Try it
                </button>
              )}
              {signIn && !changed && (
                <>
                  <p className="note">
                    {signIn === 'connected'
                      ? 'You are signed in to it.'
                      : signIn === 'ended'
                        ? 'The sign-in ended. Sign in again to use it.'
                        : 'If it asks you to sign in, do that here.'}
                  </p>
                  <button type="button" className="btn" disabled={busy} onClick={() => void (signIn === 'connected' ? signOut() : startSignIn())}>
                    {signIn === 'connected' ? 'Sign out' : signIn === 'ended' ? 'Sign in again' : 'Sign in'}
                  </button>
                </>
              )}
              <p className="note">Saving, trying and signing in ask you to confirm it is you. A chat still asks before it starts a server.</p>
              {name && <RemoveButton what={name} busy={busy} onRemove={() => void remove()} />}
            </form>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem stuck" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
