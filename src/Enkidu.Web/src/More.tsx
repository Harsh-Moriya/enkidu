import type { Status } from './api';
import { Icon } from './Icon';

/** The places that have no tab of their own. */
export function More({ status, wide, open }: { status: Status; wide: boolean; open: 'phone' }) {
  return (
    <>
      <header className="bar">
        <h1>
          <span className="sub">Enkidu {status.version.split('+')[0]} · running</span>
          More
        </h1>
      </header>
      <div className="scroll">
        <h2 className="group">Setup</h2>
        <div className="list">
          <a className="row" href="#/phone" aria-current={wide && open === 'phone' ? 'page' : undefined}>
            <span>
              <span className="t">{wide ? 'This computer' : 'This phone'}</span>
              <span className="small">notifications, appearance, devices, sign out</span>
            </span>
            <Icon name="next" />
          </a>
        </div>
      </div>
    </>
  );
}
