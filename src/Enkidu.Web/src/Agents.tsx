import { useEffect, useState } from 'react';
import { said, teamList, type Agent, type Listed } from './api';
import { DefinitionActions } from './DefinitionActions';
import { Icon } from './Icon';
import { agentName } from './names';
import { PageBar } from './PageBar';
import { go } from './route';
import { useMenu } from './useMenu';

/** The agents there are, and what is wrong with any. */
export function Agents({ wide, onChanged }: { wide: boolean; onChanged: () => Promise<unknown> }) {
  const [listed, setListed] = useState<Listed<Agent> | null>(null);
  const [problem, setProblem] = useState('');
  // Counts what was changed from here, after which the list is read again.
  const [changed, setChanged] = useState(0);
  const [asking, setAsking] = useState<{ name: string; first: 'rename' | 'remove' } | null>(null);
  useEffect(() => void teamList<Agent>('agents').then(setListed, failure => setProblem(said(failure))), [changed]);
  // A lead that has no file of its own, and one that leads, are neither renamed nor removed.
  const menu = useMenu<Agent>('Agent', agent => [
    { label: 'Open', icon: 'next', press: () => go(`/agent/${agent.id}`) },
    ...(agent.orchestrator
      ? []
      : [
          { label: 'Rename', icon: 'pen' as const, press: () => setAsking({ name: agent.name, first: 'rename' }) },
          { label: 'Remove', icon: 'bin' as const, bad: true, press: () => setAsking({ name: agent.name, first: 'remove' }) },
        ]),
  ]);
  const done = async () => {
    setChanged(count => count + 1);
    await onChanged();
  };

  return (
    <>
      <PageBar title="Agents" sub={listed ? `${listed.items.length}` : undefined} backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <button type="button" className="btn go" onClick={() => go('/agents/new')}>
            New agent
          </button>
          {listed && (
            <div className="list">
              {listed.items.map(agent => (
                // The built-in lead agent has no file, so no id of its own.
                <a key={agent.name} className="row holdable" href={`#/agent/${agent.id}`} onContextMenu={menu.hold(agent)}>
                  <span>
                    <span className="t">{agentName(agent)}</span>
                    <span className="small">{agent.description}</span>
                  </span>
                  {agent.orchestrator && <span className="tag">lead</span>}
                  <Icon name="next" />
                </a>
              ))}
            </div>
          )}
          {listed?.problems.map(one => (
            <p key={`${one.folder} ${one.reason}`} className="note problem">
              {one.folder}: {one.reason}
            </p>
          ))}
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {asking && (
            <DefinitionActions
              kind="agents"
              name={asking.name}
              first={asking.first}
              onRenamed={done}
              onRemoved={done}
              onClose={() => setAsking(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
