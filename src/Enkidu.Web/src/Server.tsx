import { useEffect, useState } from 'react';
import { backupUrl, extensions, said, serviceSettings, status, webAddress, type Extension, type ServiceSettings, type Status } from './api';
import { PageBar } from './PageBar';
import { confirm, saidOfPasskey } from './passkey';

/** How the service stands, with what is set only on the server, and a backup of what it holds. */
export function Server({ wide }: { wide: boolean }) {
  const [service, setService] = useState<Status | null>(null);
  const [address, setAddress] = useState<string | null>(null);
  const [settings, setSettings] = useState<ServiceSettings | null>(null);
  const [installed, setInstalled] = useState<Extension[]>([]);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  useEffect(() => {
    void status().then(setService, failure => setProblem(said(failure)));
    void serviceSettings().then(setSettings, failure => setProblem(said(failure)));
    void webAddress().then(setAddress, () => {});
    void extensions().then(found => setInstalled(found.items), failure => setProblem(said(failure)));
  }, []);

  // The passkey is used each time: a download cannot be asked again once it was refused.
  async function download() {
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      await confirm();
      location.assign(backupUrl);
      setDone('The download has started.');
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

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
                {settings && (
                  <div>
                    <dt>Port</dt>
                    <dd>{settings.port}</dd>
                  </div>
                )}
                {service.home && (
                  <div>
                    <dt>Home folder</dt>
                    <dd>{service.home}</dd>
                  </div>
                )}
              </dl>
              {installed.length > 0 && <h2 className="group">Extensions</h2>}
              {installed.map(extension => (
                <dl key={extension.name} className="card facts">
                  <div>
                    <dt>{extension.name}</dt>
                    <dd>{extension.problem ?? `${extension.version} · Loaded`}</dd>
                  </div>
                  {extension.lines.map(line => (
                    <div key={line.label}>
                      <dt>{line.label}</dt>
                      <dd>{line.value}</dd>
                    </div>
                  ))}
                </dl>
              ))}
              <h2 className="group">Backup</h2>
              <p className="note">A zip of chats, settings, agents, knowledge and files. Keys and the vault are not in it.</p>
              <button type="button" className="btn" disabled={busy} onClick={() => void download()}>
                Download a backup
              </button>
              <p className="note">
                The port, the sandbox and the web address are set in config.yaml on the server, where the
                service is also stopped and the web app turned off or on.
              </p>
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
