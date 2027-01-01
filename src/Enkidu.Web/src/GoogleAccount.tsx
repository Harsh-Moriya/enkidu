import { useEffect, useState, type FormEvent } from 'react';
import { disconnectGoogle, googleAccount, said, signInToGoogle, switchGoogle, type GoogleAccount, type GoogleService } from './api';
import { Confirm } from './Confirm';
import { Field } from './Field';
import { Icon, Lead, type IconName } from './Icon';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { Switch } from './Switch';
import { when } from './names';

const does: Record<GoogleService['id'], { icon: IconName; hint: string }> = {
  gmail: { icon: 'mail', hint: 'read, draft, label, send' },
  drive: { icon: 'folder', hint: 'read all, change what it made' },
  calendar: { icon: 'clock', hint: 'read and change events' },
};

const apis = ['gmail', 'drive', 'calendar-json', 'gmailmcp', 'drivemcp', 'calendarmcp'].map(api => `${api}.googleapis.com`).join(',');

/** Connecting the Google account and, once connected, what agents may do with it. */
export function GoogleAccountScreen() {
  const [account, setAccount] = useState<GoogleAccount | null>(null);
  const [wanted, setWanted] = useState<string[]>(['gmail', 'drive', 'calendar']);
  const [clientId, setClientId] = useState('');
  const [clientSecret, setClientSecret] = useState('');
  const [busy, setBusy] = useState(false);
  const [copied, setCopied] = useState(false);
  const [problem, setProblem] = useState('');
  const [leaving, setLeaving] = useState(false);
  // Counts what was disconnected here, after which it is read again.
  const [disconnected, setDisconnected] = useState(0);
  useEffect(() => void googleAccount().then(setAccount, failure => setProblem(said(failure))), [disconnected]);

  async function attempt(action: () => Promise<unknown>) {
    setBusy(true);
    setProblem('');
    try {
      await action();
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  const signIn = (services: string[], client?: { clientId: string; clientSecret: string }) =>
    attempt(async () => {
      const { url } = await confirmed(() => signInToGoogle(services, client));
      window.location.assign(url);
    });

  function connect(event: FormEvent) {
    event.preventDefault();
    void signIn(wanted, { clientId, clientSecret });
  }

  const on = account?.services.filter(service => service.on).map(service => service.id) ?? [];

  function turn(service: GoogleService) {
    // Rights that were never granted are only had by signing in again.
    if (!service.granted) {
      void signIn([...on, service.id]);
      return;
    }

    void attempt(async () =>
      setAccount(await confirmed(() => switchGoogle(service.on ? on.filter(id => id !== service.id) : [...on, service.id]))),
    );
  }

  return (
    <>
      <PageBar
        title={account && account.state !== 'none' ? 'Google' : 'Connect Google'}
        sub={account ? (account.state === 'none' ? 'once, about ten minutes' : (account.who ?? undefined)) : undefined}
        backTo="/accounts"
      />
      <div className="scroll">
        <div className="narrow">
          {account?.state === 'none' && (
            <>
              <div className="card">
                <h2>1. Make your own access</h2>
                <p>
                  Google asks for a small project of your own. Choose <b>Personal</b>: it needs no review, and only your account can use it.
                </p>
                <div className="acts">
                  <a className="btn" href="https://console.cloud.google.com/auth/overview/personal" target="_blank" rel="noreferrer">
                    Open Google Cloud
                  </a>
                  <a className="btn" href={`https://console.cloud.google.com/flows/enableapi?apiid=${apis}`} target="_blank" rel="noreferrer">
                    Turn on the APIs
                  </a>
                </div>
              </div>
              <div className="card">
                <h2>2. Make a web client</h2>
                <p>
                  Turn on <b>Use this client for an AI-powered agent</b>, and give it this address to redirect to:
                </p>
                <div className="copy">
                  <code>{account.returnAddress}</code>
                  <button
                    type="button"
                    className="icon"
                    aria-label={copied ? 'Copied' : 'Copy'}
                    onClick={() => void navigator.clipboard.writeText(account.returnAddress ?? '').then(() => setCopied(true))}
                  >
                    <Icon name={copied ? 'check' : 'copy'} />
                  </button>
                </div>
                <div className="acts">
                  <a className="btn" href="https://console.cloud.google.com/auth/clients" target="_blank" rel="noreferrer">
                    Open Clients
                  </a>
                </div>
              </div>
              <form className="asked" onSubmit={connect}>
                <div className="card">
                  <h2>3. Paste what it gives you</h2>
                  <Field label="Client ID" id="client-id">
                    <input id="client-id" className="input" required autoComplete="off" value={clientId} onChange={event => setClientId(event.target.value)} />
                  </Field>
                  <Field label="Client secret" id="client-secret">
                    <input
                      id="client-secret"
                      className="input"
                      type="password"
                      required
                      autoComplete="off"
                      value={clientSecret}
                      onChange={event => setClientSecret(event.target.value)}
                    />
                  </Field>
                </div>
                <div className="list">
                  {account.services.map(service => (
                    <Switch
                      key={service.id}
                      label={service.title}
                      hint={does[service.id].hint}
                      on={wanted.includes(service.id)}
                      onChange={turned => setWanted(now => (turned ? [...now, service.id] : now.filter(id => id !== service.id)))}
                    />
                  ))}
                </div>
                <button className="btn go" disabled={busy || wanted.length === 0}>
                  Sign in with Google
                </button>
              </form>
            </>
          )}
          {account && account.state !== 'none' && (
            <>
              {account.state === 'ended' && (
                <p className="note problem" role="status">
                  The sign-in has ended. Sign in again so that agents can use the account.
                </p>
              )}
              <div className="card">
                <h2>Without asking</h2>
                <p>Reads mail, files and events. Writes drafts, labels, files of its own and events with no guests.</p>
                <h2>Asks you each time</h2>
                <p>Sending, replying, forwarding, sharing, inviting people, cancelling events, and moving anything to the trash.</p>
                <h2>Never</h2>
                <p>Deleting for good.</p>
              </div>
              <div className="list">
                {account.services.map(service => (
                  <button
                    key={service.id}
                    type="button"
                    role="switch"
                    aria-checked={service.on}
                    aria-label={service.title}
                    className="row"
                    disabled={busy}
                    onClick={() => turn(service)}
                  >
                    <Lead icon={does[service.id].icon} />
                    <span>
                      <span className="t">{service.title}</span>
                      <span className="small">
                        {!service.granted ? 'sign in again to add it' : service.used ? `used ${when(service.used)}` : 'not used yet'}
                      </span>
                    </span>
                    <span className="toggle" />
                  </button>
                ))}
              </div>
              <button
                type="button"
                className={account.state === 'ended' ? 'btn go' : 'btn'}
                disabled={busy}
                onClick={() => void signIn(on.length > 0 ? on : account.services.filter(service => service.granted).map(service => service.id))}
              >
                Sign in again
              </button>
              <button type="button" className="btn bad" disabled={busy} onClick={() => setLeaving(true)}>
                Disconnect
              </button>
            </>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {leaving && (
            <Confirm
              label="Disconnect"
              question="Disconnect Google? Agents can no longer use your mail, files or calendar."
              yes="Disconnect"
              action={async () => {
                await confirmed(() => disconnectGoogle());
                setClientSecret('');
                setDisconnected(count => count + 1);
              }}
              onClose={() => setLeaving(false)}
            />
          )}
        </div>
      </div>
    </>
  );
}
