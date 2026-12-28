import { useEffect, useState, type FormEvent } from 'react';
import { changeDefinition, definitionOf, makeDefinition, models, said, type Definition, type Named, type Space } from './api';
import { DefinitionActions } from './DefinitionActions';
import { agentChange, agentForm, type AgentFields, type Only } from './definitionFields';
import { Field } from './Field';
import { agentName } from './names';
import { PageBar } from './PageBar';
import { goInstead, told } from './route';

const levels = ['off', 'low', 'medium', 'high', 'xhigh', 'max'];

/** A new agent, or one that is there. */
export function AgentForm({
  agent,
  within,
  spaces,
  onChanged,
}: {
  /** null for a new one. */
  agent: Named | null;
  /** The space a new one is asked for in. */
  within: string | null;
  spaces: Space[];
  onChanged: () => Promise<{ agents: Named[] }>;
}) {
  // What the file says, which the form is compared with; null for a new one, and undefined until it is read.
  const [before, setBefore] = useState<Definition | null | undefined>(agent ? undefined : null);
  const [form, setForm] = useState<AgentFields>(agentForm(null, within ?? ''));
  const [known, setKnown] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(told);
  const [problem, setProblem] = useState('');
  const name = agent?.name;

  useEffect(
    () =>
      void models().then(
        read => setKnown(read.items.filter(model => model.available).map(model => model.id)),
        () => {},
      ),
    [],
  );
  useEffect(() => {
    if (!name) {
      return;
    }

    let wanted = true;
    definitionOf('agents', name).then(
      read => {
        if (wanted) {
          setBefore(read);
          setForm(agentForm(read));
        }
      },
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [name]);

  const set = (field: 'name' | 'space' | 'description' | 'instructions' | 'model' | 'reasoning') => (event: { target: { value: string } }) =>
    setForm(now => ({ ...now, [field]: event.target.value }));

  /** A setting that is either left to the default or names what it allows. */
  const list = (field: 'tools' | 'agents' | 'spaces', label: string, usual: string) => {
    const value: Only = form[field];
    const put = (changed: Partial<Only>) => setForm(now => ({ ...now, [field]: { ...now[field], ...changed } }));
    return (
      <>
        <Field label={label} id={field}>
          <select id={field} className="input" value={value.named ? 'named' : ''} onChange={event => put({ named: event.target.value === 'named' })}>
            <option value="">{usual}</option>
            <option value="named">Only these</option>
          </select>
        </Field>
        {value.named && (
          <input
            className="input"
            aria-label={`${label}: names`}
            autoCapitalize="off"
            placeholder="names, separated by commas; empty for none"
            value={value.list}
            onChange={event => put({ list: event.target.value })}
          />
        )}
      </>
    );
  };

  async function save(event: FormEvent) {
    event.preventDefault();
    const asked = agentChange(form, before ?? null);
    setDone('');
    setProblem('');
    if (!asked) {
      setDone('Nothing was changed.');
      return;
    }

    setBusy(true);
    try {
      if (agent) {
        const { message } = await changeDefinition('agents', agent.name, asked);
        setDone(message);
        const read = await definitionOf('agents', agent.name);
        setBefore(read);
        setForm(agentForm(read));
        await onChanged();
      } else {
        const { message } = await makeDefinition('agents', asked);
        const made = (await onChanged()).agents.find(one => one.name === asked.name);
        goInstead(made ? `/agent/${made.id}` : '/agents', message);
        return;
      }
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar title={agent ? agentName(agent) : 'New agent'} sub={agent ? 'agent' : undefined} backTo="/agents" />
      <div className="scroll">
        <div className="narrow">
          {before !== undefined && (
            <form className="asked" onSubmit={save}>
              {!agent && (
                <>
                  <Field label="Name" id="name">
                    <input id="name" className="input" required autoCapitalize="off" value={form.name} onChange={set('name')} />
                  </Field>
                  {spaces.length > 0 && (
                    <Field label="Works" id="space">
                      <select id="space" className="input" value={form.space} onChange={set('space')}>
                        <option value="">Everywhere</option>
                        {spaces.map(space => (
                          <option key={space.id} value={space.name}>
                            Only in {space.name}
                          </option>
                        ))}
                      </select>
                    </Field>
                  )}
                </>
              )}
              <Field label="Description" id="description">
                <input id="description" className="input" required value={form.description} onChange={set('description')} />
              </Field>
              <Field label="Instructions" id="instructions">
                <textarea id="instructions" className="input" rows={6} value={form.instructions} onChange={set('instructions')} />
              </Field>
              <Field label="Model" id="model">
                <input id="model" className="input" list="models" autoCapitalize="off" placeholder="the default" value={form.model} onChange={set('model')} />
              </Field>
              <datalist id="models">
                {known.map(id => (
                  <option key={id} value={id} />
                ))}
              </datalist>
              <Field label="Reasoning" id="reasoning">
                <select id="reasoning" className="input" value={form.reasoning} onChange={set('reasoning')}>
                  <option value="">As the server and the model have it</option>
                  {levels.map(level => (
                    <option key={level} value={level}>
                      {level}
                    </option>
                  ))}
                </select>
              </Field>
              {list('tools', 'Tools', 'All of them')}
              {list('agents', 'May hand work to agents', 'As by default')}
              {list('spaces', 'May hand work to spaces', 'As by default')}
              <button className="btn go" disabled={busy}>
                {agent ? 'Save' : 'Make the agent'}
              </button>
            </form>
          )}
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          {agent && !agent.orchestrator && (
            <DefinitionActions
              key={agent.name}
              kind="agents"
              name={agent.name}
              onRenamed={async message => {
                setDone(message);
                await onChanged();
              }}
              onRemoved={async () => {
                await onChanged();
                goInstead('/agents');
              }}
            />
          )}
        </div>
      </div>
    </>
  );
}
