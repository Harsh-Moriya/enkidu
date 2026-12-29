import { useEffect, useState } from 'react';
import { backupUrl, said, setTimeZone, status, webAddress, type Status } from './api';
import { zoneOptions } from './options';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirm, saidOfPasskey } from './passkey';
import { Select } from './Select';

const zones = Intl.supportedValuesOf('timeZone');

/** How the service stands, its time zone and a backup of what it holds. */
export function Server({ wide }: { wide: boolean }) {
  const [service, setService] = useState<Status | null>(null);
  const [address, setAddress] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  const read = () => status().then(setService, failure => setProblem(said(failure)));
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
              <Field label="Time zone" id="zone">
                <Select
                  id="zone"
                  label="Time zone"
                  search="Search time zones"
                  value={service.timeZone?.set ? service.timeZone.id : ''}
                  options={[
                    { value: '', title: "The server's own", small: service.timeZone?.set ? '' : service.timeZone?.id },
                    ...zoneOptions(zones, service.timeZone?.set ? service.timeZone.id : ''),
                  ]}
                  onChange={chosen => choose(chosen || null)}
                />
              </Field>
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
