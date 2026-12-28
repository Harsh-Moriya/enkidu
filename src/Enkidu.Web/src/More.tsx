import type { Status } from './api';
import { Icon } from './Icon';

/** The places that have no tab of their own. */
export function More({
  status,
  waiting,
  wide,
  open,
}: {
  status: Status;
  /** How many suggestions wait; null until it is read. */
  waiting: number | null;
  wide: boolean;
  open: 'suggestions' | 'changes' | 'phone';
}) {
  // A computer shows one of them beside the list, which is said here.
  const row = (place: typeof open, name: string, hint: string) => (
    <a className="row" href={`#/${place}`} aria-current={wide && open === place ? 'page' : undefined}>
      <span>
        <span className="t">{name}</span>
        <span className="small">{hint}</span>
      </span>
      <Icon name="next" />
    </a>
  );

  return (
    <>
      <header className="bar">
        <h1>
          <span className="sub">Enkidu {status.version.split('+')[0]} · running</span>
          More
        </h1>
      </header>
      <div className="scroll">
        <h2 className="group">Review</h2>
        <div className="list">
          {row('suggestions', 'Suggestions', waiting === null ? ' ' : waiting === 0 ? 'nothing waiting' : `${waiting} waiting`)}
          {row('changes', 'Changes', 'what was changed, and undo')}
        </div>
        <h2 className="group">Setup</h2>
        <div className="list">{row('phone', wide ? 'This computer' : 'This phone', 'notifications, appearance, devices, sign out')}</div>
      </div>
    </>
  );
}
