import { useEffect, useState, type FormEvent } from 'react';
import { changeDefinition, definitionOf, makeDefinition, said, type Definition, type Named, type Space } from './api';
import { DefinitionActions } from './DefinitionActions';
import { spaceChange, spaceForm, type SpaceFields } from './definitionFields';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { goInstead } from './route';
import { Select } from './Select';

const sandbox = (space: Space) => {
  const mode = space.sandbox === 'off' ? 'off' : space.sandbox === null ? 'as the server is set' : 'on';
  const network = space.sandboxNetwork === null ? '' : space.sandboxNetwork ? ', with network' : ', without network';
  return mode + network;
};

/** A new space, or the settings of one. */
export function SpaceForm({
  space,
  agents,
  onChanged,
}: {
  /** null for a new one. */
  space: Space | null;
  agents: Named[];
  /** Reads the names again, and gives the spaces as they are then. */
  onChanged: () => Promise<{ spaces: Space[] }>;
}) {
  // What the file says, which the form is compared with; null for a new one, and undefined until it is read.
  const [before, setBefore] = useState<Definition | null | undefined>(space ? undefined : null);
  const [form, setForm] = useState<SpaceFields>(spaceForm(null));
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  const name = space?.name;

  useEffect(() => {
    if (!name) {
      return;
    }

    let wanted = true;
    definitionOf('spaces', name).then(
      read => {
        if (wanted) {
          setBefore(read);
          setForm(spaceForm(read));
        }
      },
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [name]);

  const set = (field: keyof SpaceFields) => (event: { target: { value: string } }) =>
    setForm(now => ({ ...now, [field]: event.target.value }));
  // Those that can answer a chat here: the agents that work everywhere, and the space's own by their own names.
  const leads = agents
    .filter(agent => !agent.orchestrator && (!agent.space || agent.space === name))
    .map(agent => agent.name.slice(agent.name.indexOf(':') + 1));

  async function save(event: FormEvent) {
    event.preventDefault();
    const asked = spaceChange(form, before ?? null);
    setDone('');
    setProblem('');
    if (!asked) {
      setDone('Nothing was changed.');
      return;
    }

    setBusy(true);
    try {
      if (space) {
        const { message } = await changeDefinition('spaces', space.name, asked);
        setDone(message);
        const read = await definitionOf('spaces', space.name);
        setBefore(read);
        setForm(spaceForm(read));
        await onChanged();
      } else {
        const { message } = await makeDefinition('spaces', asked);
        const made = (await onChanged()).spaces.find(one => one.name === asked.name);
        goInstead(made ? `/space/${made.id}` : '/spaces', message);
        return;
      }
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar
        title={space?.name ?? 'New space'}
        sub={space ? 'space settings' : undefined}
        backTo={space ? `/space/${space.id}` : '/spaces'}
      />
      <div className="scroll">
        <div className="narrow">
          {before !== undefined && (
            <form className="asked" onSubmit={save}>
              {!space && (
                <Field label="Name" id="name">
                  <input id="name" className="input" required autoCapitalize="off" value={form.name} onChange={set('name')} />
                </Field>
              )}
              <Field label="Description" id="description">
                <input id="description" className="input" required value={form.description} onChange={set('description')} />
              </Field>
              <Field label="Instructions" id="instructions">
                <textarea id="instructions" className="input" rows={6} value={form.instructions} onChange={set('instructions')} />
              </Field>
              {space && (
                <Field label="Lead agent" id="lead">
                  <Select
                    id="lead"
                    label="Lead agent"
                    value={form.lead}
                    options={[
                      { value: '', title: 'The lead agent' },
                      ...[...new Set([...leads, ...(form.lead ? [form.lead] : [])])].map(one => ({ value: one, title: one })),
                    ]}
                    onChange={lead => setForm(now => ({ ...now, lead }))}
                  />
                </Field>
              )}
              <Field label="Folder on the server" id="folder">
                <input id="folder" className="input" autoCapitalize="off" placeholder="none" value={form.folder} onChange={set('folder')} />
              </Field>
              {space && <p className="note">Sandbox: {sandbox(space)}.</p>}
              <button className="btn go" disabled={busy}>
                {space ? 'Save' : 'Make the space'}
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
          {space && (
            <DefinitionActions
              key={space.name}
              kind="spaces"
              name={space.name}
              onRenamed={async message => {
                setDone(message);
                await onChanged();
              }}
              onRemoved={async () => {
                await onChanged();
                goInstead('/spaces');
              }}
            />
          )}
        </div>
      </div>
    </>
  );
}
