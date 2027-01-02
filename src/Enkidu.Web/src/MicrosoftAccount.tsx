import { useEffect, useState, type FormEvent } from 'react';
import { disconnectMicrosoft, microsoftAccount, said, signInToMicrosoft, switchMicrosoft, type MicrosoftAccount, type MicrosoftCode } from './api';
import { Confirm } from './Confirm';
import { Connected } from './Connected';
import { Field } from './Field';
import type { IconName } from './Icon';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { Switch } from './Switch';

const hints: Record<string, string> = { mail: 'read, draft, sort, send', calendar: 'read and change events', files: 'find, read and save' };

const icons: Record<string, IconName> = { mail: 'mail', calendar: 'clock', files: 'folder' };

/** Connecting the Microsoft account with a code typed on Microsoft's page and, once connected, what agents may do with it. */
export function MicrosoftAccountScreen() {
  const [account, setAccount] = useState<MicrosoftAccount | null>(null);
  const [wanted, setWanted] = useState<string[]>(['mail', 'calendar', 'files']);
  const [clientId, setClientId] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const [leaving, setLeaving] = useState(false);

  const read = () => microsoftAccount().then(setAccount, failure => setProblem(said(failure)));
  useEffect(() => void read(), []);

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

  const signIn = (services: string[], application?: string) =>
    attempt(async () => {
      await confirmed(() => signInToMicrosoft(services, application));
      await read();
    });

  function connect(event: FormEvent) {
    event.preventDefault();
    void signIn(wanted, clientId);
  }

  const waiting = account?.waiting;

  return (
    <>
      <PageBar
        title={account && account.state !== 'none' ? 'Microsoft' : 'Connect Microsoft'}
        sub={account ? (account.state === 'none' ? 'Outlook, calendar and OneDrive' : (account.who ?? undefined)) : undefined}
        backTo="/accounts"
      />
      <div className="scroll">
        <div className="narrow">
          {waiting && (
            <Waiting
              key={waiting.code}
              waiting={waiting}
              onPoll={read}
              onCancel={account.state === 'none' ? () => void attempt(async () => (await confirmed(() => disconnectMicrosoft()), await read())) : undefined}
            />
          )}
          {account?.failed && !waiting && (
            <p className="note problem" role="status">
              {account.failed}
            </p>
          )}
          {account?.state === 'none' && !waiting && (
            <>
              <div className="card">
                <h2>1. Register an app</h2>
                <p>
                  Choose <b>Personal accounts only</b> and leave the redirect address empty. Then, under Authentication, turn on{' '}
                  <b>Allow public client flows</b>.
                </p>
                <div className="acts">
                  <a
                    className="btn"
                    href="https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade"
                    target="_blank"
                    rel="noreferrer"
                  >
                    Open App registrations
                  </a>
                </div>
              </div>
              <form className="asked" onSubmit={connect}>
                <div className="card">
                  <h2>2. Paste its ID</h2>
                  <Field label="Application (client) ID" id="application-id">
                    <input
                      id="application-id"
                      className="input"
                      required
                      autoComplete="off"
                      value={clientId}
                      onChange={event => setClientId(event.target.value)}
                    />
                  </Field>
                </div>
                <div className="list">
                  {account.services.map(service => (
                    <Switch
                      key={service.id}
                      label={service.title}
                      hint={hints[service.id]}
                      on={wanted.includes(service.id)}
                      onChange={turned => setWanted(now => (turned ? [...now, service.id] : now.filter(id => id !== service.id)))}
                    />
                  ))}
                </div>
                <button className="btn go" disabled={busy || wanted.length === 0}>
                  Sign in with Microsoft
                </button>
              </form>
            </>
          )}
          {account && account.state !== 'none' && (
            <Connected
              state={account.state}
              services={account.services}
              icons={icons}
              free="Reads mail, events and files. Writes drafts, marks and files mail, makes and changes events with no guests, and saves new files."
              asks="Sending, replying, forwarding, inviting people, changing a meeting of yours, answering an invitation, deleting an event, replacing a file, and moving mail or files to the bin."
              never="Sharing a file, or deleting mail or files for good."
              busy={busy}
              onSignIn={services => void signIn(services)}
              onSwitch={services => void attempt(async () => setAccount(await confirmed(() => switchMicrosoft(services))))}
              onDisconnect={() => setLeaving(true)}
            />
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {leaving && (
            <Confirm
              label="Disconnect"
              question="Disconnect Microsoft? Agents can no longer use your mail, calendar or files."
              yes="Disconnect"
              action={async () => {
                await confirmed(() => disconnectMicrosoft());
                await read();
              }}
              onClose={() => setLeaving(false)}
            />
          )}
        </div>
      </div>
    </>
  );
}

/** The code to type, and how long it still holds. */
function Waiting({ waiting, onPoll, onCancel }: { waiting: MicrosoftCode; onPoll: () => unknown; onCancel?: () => void }) {
  const [seconds, setSeconds] = useState(() => left(waiting.until));
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    // The service does the asking of Microsoft; this only looks whether it has its answer.
    let ticks = 0;
    const timer = window.setInterval(() => {
      setSeconds(left(waiting.until));
      if (++ticks % 3 === 0) {
        void onPoll();
      }
    }, 1000);
    return () => window.clearInterval(timer);
  }, []);

  return (
    <div className="card">
      <h2>Type this code at Microsoft</h2>
      <p className="code-in">{waiting.code}</p>
      <div className="acts">
        <a className="btn go" href={waiting.url} target="_blank" rel="noreferrer">
          Open Microsoft
        </a>
        <button type="button" className="btn" onClick={() => void navigator.clipboard.writeText(waiting.code).then(() => setCopied(true))}>
          {copied ? 'Copied' : 'Copy the code'}
        </button>
      </div>
      <p className="small" role="status">
        Waiting for you · {Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, '0')} left
      </p>
      {onCancel && (
        <button type="button" className="btn" onClick={onCancel}>
          Start over
        </button>
      )}
    </div>
  );
}

const left = (until: string) => Math.max(0, Math.round((Date.parse(until) - Date.now()) / 1000));
