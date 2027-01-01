import type { AccountService, SignInState } from './api';
import { Lead, type IconName } from './Icon';
import { when } from './names';

/** What is shown of an account once it is signed in to: what asks first, which parts agents may use, and the way out. */
export function Connected({
  state,
  services,
  icons,
  free,
  asks,
  never,
  busy,
  onSignIn,
  onSwitch,
  onDisconnect,
}: {
  state: SignInState;
  services: AccountService[];
  icons: Record<string, IconName>;
  free: string;
  asks: string;
  never: string;
  busy: boolean;
  /** Signs in again, to these parts. */
  onSignIn: (services: string[]) => void;
  /** Lets agents use these parts, which the sign-in has rights for. */
  onSwitch: (services: string[]) => void;
  onDisconnect: () => void;
}) {
  const on = services.filter(service => service.on).map(service => service.id);

  function turn(service: AccountService) {
    // Rights that were never granted are only had by signing in again.
    if (!service.granted) {
      onSignIn([...on, service.id]);
    } else {
      onSwitch(service.on ? on.filter(id => id !== service.id) : [...on, service.id]);
    }
  }

  return (
    <>
      {state === 'ended' && (
        <p className="note problem" role="status">
          The sign-in has ended. Sign in again so that agents can use the account.
        </p>
      )}
      <div className="card">
        <h2>Without asking</h2>
        <p>{free}</p>
        <h2>Asks you each time</h2>
        <p>{asks}</p>
        <h2>Never</h2>
        <p>{never}</p>
      </div>
      <div className="list">
        {services.map(service => (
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
            <Lead icon={icons[service.id]} />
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
        className={state === 'ended' ? 'btn go' : 'btn'}
        disabled={busy}
        onClick={() => onSignIn(on.length > 0 ? on : services.filter(service => service.granted).map(service => service.id))}
      >
        Sign in again
      </button>
      <button type="button" className="btn bad" disabled={busy} onClick={onDisconnect}>
        Disconnect
      </button>
    </>
  );
}
