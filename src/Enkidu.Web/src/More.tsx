import { useEffect, useState } from 'react';
import { devices, post, removeDevice, type Device, type Status } from './api';
import { when } from './names';
import { said } from './passkey';
import { supported, usePush } from './push';
import { applyTheme, savedTheme, type Theme } from './theme';

export function More({ status, wide, onSignedOut }: { status: Status; wide: boolean; onSignedOut: () => void }) {
  const [theme, setTheme] = useState(savedTheme);
  const [known, setKnown] = useState<Device[]>([]);
  // The one asked to be removed, until it is confirmed.
  const [removing, setRemoving] = useState<string | null>(null);
  const [problem, setProblem] = useState('');
  const push = usePush();

  const load = () => devices().then(setKnown, failure => setProblem(said(failure)));
  useEffect(() => void load(), []);

  const themes: [Theme, string][] = [
    ['phone', wide ? 'Computer' : 'Phone'],
    ['light', 'Light'],
    ['dark', 'Dark'],
  ];

  function choose(chosen: Theme) {
    applyTheme(chosen);
    setTheme(chosen);
  }

  async function remove(name: string) {
    setProblem('');
    try {
      await removeDevice(name);
    } catch (failure) {
      setProblem(said(failure));
    }

    setRemoving(null);
    void load();
  }

  async function signOut() {
    try {
      await post('/auth/signout');
      onSignedOut();
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  return (
    <>
      <header className="bar">
        <h1>
          <span className="sub">Enkidu {status.version.split('+')[0]} · running</span>
          More
        </h1>
      </header>
      <main className="scroll">
        <div className="narrow">
          <h2 className="group">Notifications</h2>
          {!supported && <p className="note">This browser cannot be sent notifications.</p>}
          {push.state && (
            <div className="list">
              <Switch
                label={wide ? 'On this computer' : 'On this phone'}
                hint="approvals, questions, reports and replies"
                on={push.state.on}
                onChange={on => void (on ? push.turnOn(push.state!.details) : push.turnOff())}
              />
              {push.state.on && (
                <Switch
                  label="Show what is asked"
                  hint="off: only that something is, with no Yes or No"
                  on={push.state.details}
                  onChange={details => void push.turnOn(details)}
                />
              )}
            </div>
          )}
          {push.blocked && <p className="note">Notifications are blocked for this site in the browser's settings.</p>}
          <p className="problem" role="alert">
            {push.problem}
          </p>
          <h2 className="group">Appearance</h2>
          <div className="seg">
            {themes.map(([value, label]) => (
              <button key={value} type="button" aria-pressed={theme === value} onClick={() => choose(value)}>
                {label}
              </button>
            ))}
          </div>
          <h2 className="group">Signed-in devices</h2>
          <ul className="list" aria-label="Signed-in devices">
            {known.map(device => (
              <li key={device.name} className="row">
                <span>
                  <span className="t">{device.name}</span>
                  <span className="small">{device.current ? `this device · added ${when(device.addedAt)}` : `last used ${when(device.lastUsedAt)}`}</span>
                </span>
                {!device.current &&
                  (removing === device.name ? (
                    <>
                      <button type="button" className="danger" onClick={() => void remove(device.name)}>
                        Confirm
                      </button>
                      <button type="button" className="quiet" onClick={() => setRemoving(null)}>
                        Keep
                      </button>
                    </>
                  ) : (
                    <button type="button" className="danger" onClick={() => setRemoving(device.name)}>
                      Remove
                    </button>
                  ))}
              </li>
            ))}
          </ul>
          <p className="note">To add a device, run enkidu web pair on the server.</p>
          <button type="button" className="btn" onClick={() => void signOut()}>
            Sign out
          </button>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </main>
    </>
  );
}

function Switch({ label, hint, on, onChange }: { label: string; hint: string; on: boolean; onChange: (on: boolean) => void }) {
  return (
    <button type="button" role="switch" aria-checked={on} className="row" onClick={() => onChange(!on)}>
      <span>
        <span className="t">{label}</span>
        <span className="small">{hint}</span>
      </span>
      <span className="toggle" />
    </button>
  );
}
