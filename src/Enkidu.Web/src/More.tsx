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
  /** The address of the one a computer shows beside the list. */
  open: string;
}) {
  const row = (place: string, name: string, hint: string) => (
    <a key={place} className="row" href={`#/${place}`} aria-current={wide && open === place ? 'page' : undefined}>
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
        <h2 className="group">What it knows and made</h2>
        <div className="list">
          {row('knowledge', 'Knowledge', 'documents agents can read')}
          {row('files', 'Files', 'what agents made, and what you put there')}
          {row('memory', 'Memory', 'what it remembers about you and its work')}
        </div>
        <h2 className="group">Team</h2>
        <div className="list">
          {row('agents', 'Agents', 'who does the work, and with what')}
          {row('skills', 'Skills and tools', 'skills, your tools, MCP servers')}
        </div>
        <h2 className="group">Setup</h2>
        <div className="list">
          {row('settings', 'Settings', 'models, limits, time zone')}
          {row('models', 'Models and providers', 'what answers, and the keys for it')}
          {row('permissions', 'Permissions', 'what runs, what asks, what never does')}
          {row('vault', 'Vault', 'sign-ins for agents to use')}
          {row('telegram', 'Telegram', 'the bot and its chat')}
          {row('usage', 'Usage', 'what the models cost')}
          {row('server', 'Server', 'status and backup')}
          {row('phone', wide ? 'This computer' : 'This phone', 'notifications, appearance, devices, sign out')}
        </div>
      </div>
    </>
  );
}
