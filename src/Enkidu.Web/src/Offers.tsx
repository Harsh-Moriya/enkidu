import { useState } from 'react';
import { useInstall } from './install';
import { usePush } from './push';

const dismissed = (offer: string) => localStorage.getItem(`enkidu.not-now.${offer}`) !== null;

/** What the app offers to do for this device until it is done or put off: send notifications, and be installed. */
export function Offers({ wide }: { wide: boolean }) {
  const push = usePush();
  const install = useInstall();
  const [, setPutOff] = useState(0);

  function notNow(offer: string) {
    localStorage.setItem(`enkidu.not-now.${offer}`, '');
    setPutOff(count => count + 1);
  }

  return (
    <>
      {push.state && !push.state.on && !push.blocked && !dismissed('push') && (
        <div className="card offer">
          <p>Get approvals and reports with the app closed.</p>
          <div className="acts">
            <button type="button" className="btn go" onClick={() => void push.turnOn()}>
              Turn on notifications
            </button>
            <button type="button" className="link" onClick={() => notNow('push')}>
              Not now
            </button>
          </div>
          {push.problem && <p className="problem">{push.problem}</p>}
        </div>
      )}
      {install && !dismissed('install') && (
        <div className="card offer">
          <p>{wide ? 'Keep Enkidu as an app of its own.' : 'Keep Enkidu on your home screen.'}</p>
          <div className="acts">
            <button type="button" className="btn" onClick={install}>
              Add it
            </button>
            <button type="button" className="link" onClick={() => notNow('install')}>
              Not now
            </button>
          </div>
        </div>
      )}
    </>
  );
}
