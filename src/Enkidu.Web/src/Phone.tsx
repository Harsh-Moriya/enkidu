import { useEffect, useState } from 'react';
import { devices, post, removeDevice, said, type Device } from './api';
import { when } from './names';
import { PageBar } from './PageBar';
import { supported, usePush } from './push';
import { Switch } from './Switch';
import { applyTheme, savedTheme, type Theme } from './theme';

/** What belongs to this device: its notifications and appearance, the signed-in devices and signing out. */
export function Phone({ wide, onSignedOut }: { wide: boolean; onSignedOut: () => void }) {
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
      <PageBar title={wide ? 'This computer' : 'This phone'} backTo={wide ? undefined : '/more'} />
      <div className="scroll">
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
          {push.state?.on && !wide && (
            <p className="note">If they come late, let the browser use the battery without limits, in the phone's settings.</p>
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
      </div>
    </>
  );
}
