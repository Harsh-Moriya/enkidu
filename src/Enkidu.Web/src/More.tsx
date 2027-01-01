import type { Status } from './api';
import { Icon, Lead, type IconName } from './Icon';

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
  const row = (place: string, icon: IconName, name: string, hint: string) => (
    <a key={place} className="row" href={`#/${place}`} aria-current={wide && open === place ? 'page' : undefined}>
      <Lead icon={icon} />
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
          {row('suggestions', 'bulb', 'Suggestions', waiting === null ? ' ' : waiting === 0 ? 'nothing waiting' : `${waiting} waiting`)}
          {row('changes', 'undo', 'Changes', 'what was changed, and undo')}
          {row('removed', 'bin', 'Removed', 'restore it, or delete it for good')}
        </div>
        <h2 className="group">What it knows and made</h2>
        <div className="list">
          {row('knowledge', 'book', 'Knowledge', 'documents agents can read')}
          {row('files', 'folder', 'Files', 'what agents made, and what you put there')}
          {row('memory', 'heart', 'Memory', 'what it remembers about you and its work')}
        </div>
        <h2 className="group">Team</h2>
        <div className="list">
          {row('agents', 'users', 'Agents', 'who does the work, and with what')}
          {row('skills', 'wrench', 'Skills and tools', 'skills, your tools, MCP servers')}
        </div>
        <h2 className="group">Setup</h2>
        <div className="list">
          {row('settings', 'gear', 'Settings', 'models, limits, time zone')}
          {row('models', 'sliders', 'Models and providers', 'what answers, and the keys for it')}
          {row('permissions', 'shield', 'Permissions', 'what runs, what asks, what never does')}
          {row('accounts', 'plug', 'Accounts', 'services you signed in to')}
          {row('vault', 'key', 'Vault', 'sign-ins for agents to use')}
          {row('telegram', 'plane', 'Telegram', 'the bot and its chat')}
          {row('notify', 'bell', 'Telegram notifications', 'a second bot that only sends')}
          {row('usage', 'chart', 'Usage', 'what the models cost')}
          {row('server', 'server', 'Server', 'status and backup')}
          {row('phone', 'phone', wide ? 'This computer' : 'This phone', 'notifications, appearance, devices, sign out')}
        </div>
      </div>
    </>
  );
}
