import { useEffect, useState, type FormEvent } from 'react';
import { backupUrl, said, setTimeZone, status, webAddress, type Status } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirm, saidOfPasskey } from './passkey';

const zones = Intl.supportedValuesOf('timeZone');

/** How the service stands, its time zone and a backup of what it holds. */
export function Server({ wide }: { wide: boolean }) {
  const [service, setService] = useState<Status | null>(null);
  const [address, setAddress] = useState<string | null>(null);
  const [zone, setZone] = useState('');
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  const read = () =>
    status().then(
      now => {
        setService(now);
        setZone(now?.timeZone?.id ?? '');
      },
      failure => setProblem(said(failure)),
    );
  useEffect(() => {
    void read();
    void webAddress().then(setAddress, () => {});
  }, []);

  async function attempt(action: () => Promise<unknown>, words: string) {
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      await action();
      setDone(words);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  function choose(chosen: string | null) {
    void attempt(async () => {
      await setTimeZone(chosen);
      await read();
    }, 'Saved the time zone.');
  }

  function save(event: FormEvent) {
    event.preventDefault();
    choose(zone.trim());
  }

  // The passkey is used each time: a download cannot be asked again once it was refused.
  const download = () =>
    attempt(async () => {
      await confirm();
      location.assign(backupUrl);
    }, 'The download has started.');

  const sandbox = service?.sandbox;

  return (
    <>
      <PageBar title="Server" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {service && (
            <>
              <dl className="card facts">
                <div>
                  <dt>Version</dt>
                  <dd>{service.version.split('+')[0]}</dd>
                </div>
                {sandbox && (
                  <div>
                    <dt>Sandbox</dt>
                    <dd>
                      {sandbox.mode === 'off'
                        ? 'off'
                        : sandbox.available
                          ? `on · ${sandbox.memoryMb} MB · ${sandbox.network ? 'network' : 'no network'}`
                          : `not available: ${sandbox.reason}`}
                    </dd>
                  </div>
                )}
                {address && (
                  <div>
                    <dt>Web app</dt>
                    <dd>{address}</dd>
                  </div>
                )}
                {service.home && (
                  <div>
                    <dt>Home folder</dt>
                    <dd>{service.home}</dd>
                  </div>
                )}
              </dl>
              <form className="asked" onSubmit={save}>
                <Field label="Time zone" id="zone">
                  <input id="zone" className="input" list="zones" required value={zone} onChange={event => setZone(event.target.value)} />
                </Field>
                <datalist id="zones">
                  {zones.map(one => (
                    <option key={one} value={one} />
                  ))}
                </datalist>
                <button className="btn" disabled={busy}>
                  Set the time zone
                </button>
              </form>
              {service.timeZone?.set && (
                <button type="button" className="btn" disabled={busy} onClick={() => choose(null)}>
                  Use the server's own
                </button>
              )}
              <h2 className="group">Backup</h2>
              <p className="note">A zip of chats, settings, agents, knowledge and files. Keys and the vault are not in it.</p>
              <button type="button" className="btn" disabled={busy} onClick={() => void download()}>
                Download a backup
              </button>
              <p className="note">Stopping the service and turning the web app off or on are done on the server.</p>
            </>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
