import { useEffect, useState } from 'react';
import { said, teamList, type Agent, type Listed } from './api';
import { Icon } from './Icon';
import { agentName } from './names';
import { PageBar } from './PageBar';
import { go } from './route';

/** The agents there are, and what is wrong with any. */
export function Agents({ wide }: { wide: boolean }) {
  const [listed, setListed] = useState<Listed<Agent> | null>(null);
  const [problem, setProblem] = useState('');
  useEffect(() => void teamList<Agent>('agents').then(setListed, failure => setProblem(said(failure))), []);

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
                <a key={agent.name} className="row" href={`#/agent/${agent.id}`}>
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
        </div>
      </div>
    </>
  );
}
