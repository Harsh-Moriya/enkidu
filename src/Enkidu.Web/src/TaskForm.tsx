import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { agents as readAgents, changeTask, extensions, makeTask, tasks, type Named, type Runner, type Task } from './api';
import { presentZone, zoneOptions } from './options';
import { Field } from './Field';
import { Icon } from './Icon';
import { agentName } from './names';
import { confirmed, saidOfPasskey } from './passkey';
import { back, goInstead } from './route';
import { weekdays, type Schedule } from './schedule';
import { Select } from './Select';
import { Switch } from './Switch';
import { changeOf, formOf, runnerChoices, type TaskFields as Fields } from './taskFields';

const zones = Intl.supportedValuesOf('timeZone');

const often: [Schedule['every'], string][] = [
  ['day', 'Every day'],
  ['weekday', 'Every weekday'],
  ['week', 'Every week'],
  ['month', 'Every month'],
  ['custom', 'Custom (cron)'],
];

const whens: [Fields['when'], string][] = [
  ['none', 'No time'],
  ['once', 'Once'],
  ['repeats', 'Repeats'],
];

/** Makes a task, or changes what one says. */
export function TaskForm({ task, spaces, onChanged }: { task: Task | null; spaces: Named[]; onChanged: () => Promise<void> }) {
  // Kept as it was when the form was opened, so that only what was changed here is sent.
  const [before] = useState(task);
  const [form, setForm] = useState(() => formOf(task, presentZone(Intl.DateTimeFormat().resolvedOptions().timeZone)));
  const [agents, setAgents] = useState<Named[]>([]);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const spaceId = spaces.find(space => space.name === form.space)?.id ?? null;
  const [runners, setRunners] = useState<Runner[] | null>(null);
  // Offered once they are known, so that one that is there is not first called missing.
  const doers = runners ? runnerChoices(runners, form.runner) : [];

  useEffect(() => {
    extensions().then(
      found => setRunners(found.runners),
      () => {},
    );
  }, []);

  useEffect(() => {
    let wanted = true;
    readAgents(spaceId).then(
      // Outside a space only the agents of none can do a task.
      list => wanted && setAgents(spaceId ? list : list.filter(agent => !agent.space)),
      () => {},
    );
    return () => {
      wanted = false;
    };
  }, [spaceId]);

  const set = (more: Partial<Fields>) => setForm(now => ({ ...now, ...more }));

  async function save(event: FormEvent) {
    event.preventDefault();
    const change = changeOf(form, before);
    if (!change) {
      back('/tasks');
      return;
    }

    setBusy(true);
    setProblem('');
    try {
      if (before) {
        await confirmed(() => changeTask(before.name, change));
        await onChanged();
        back(`/task/${before.id}`);
      } else {
        await confirmed(() => makeTask(change));
        const made = (await tasks()).items.find(one => one.name === change.name);
        await onChanged();
        goInstead(made ? `/task/${made.id}` : '/tasks');
      }
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  const field = (label: string, id: keyof Fields, control: ReactNode) => (
    <Field key={id} label={label} id={id}>
      {control}
    </Field>
  );
  const text = (label: string, key: 'name' | 'title' | 'at' | 'time' | 'day' | 'cron' | 'cap' | 'hold' | 'folder', more: object = {}) =>
    field(
      label,
      key,
      <input id={key} className="input" autoCapitalize="off" value={form[key]} onChange={event => set({ [key]: event.target.value })} {...more} />,
    );
  const choice = <K extends keyof Fields>(label: string, key: K, options: [Fields[K] & string, string][]) =>
    field(
      label,
      key,
      <Select
        id={key}
        label={label}
        value={form[key] as string}
        options={options.map(([value, title]) => ({ value, title }))}
        onChange={value => set({ [key]: value })}
      />,
    );

  return (
    <>
      <header className="bar chat">
        <button type="button" className="icon back" aria-label="Back" onClick={() => back('/tasks')}>
          <Icon name="back" />
        </button>
        <h1>
          <span className="title">{before ? before.name : 'New task'}</span>
          <span className="sub">{before ? 'edit' : 'held until it is released'}</span>
        </h1>
      </header>
      <div className="scroll">
        <form className="narrow" onSubmit={save}>
          {!before && (
            <>
              {text('Name', 'name', { required: true, placeholder: 'morning-summary' })}
              {spaces.length > 0 && choice('Space', 'space', [['', 'No space'], ...spaces.map(space => [space.name, space.name] as [string, string])])}
            </>
          )}
          {text('What it is, on one line', 'title', { required: true, autoCapitalize: 'sentences' })}
          {field(
            'What the agent is asked to do',
            'prompt',
            <textarea id="prompt" className="input" rows={5} required value={form.prompt} onChange={event => set({ prompt: event.target.value })} />,
          )}

          <h2 className="group">When</h2>
          <div className="seg">
            {whens.map(([value, label]) => (
              <button key={value} type="button" aria-pressed={form.when === value} onClick={() => set({ when: value })}>
                {label}
              </button>
            ))}
          </div>
          {form.when === 'none' && <p className="note">It runs as soon as it is released.</p>}
          {form.when === 'repeats' && (
            <>
              {choice('How often', 'every', often)}
              {form.every === 'week' && choice('On', 'weekday', weekdays.map((day, index) => [String(index), day] as [string, string]))}
              {form.every === 'month' && text('Day of the month', 'day', { type: 'number', min: 1, max: 31, required: true })}
              {form.every === 'custom'
                ? text('Cron: minute, hour, day, month, weekday', 'cron', { required: true, placeholder: '0 */2 * * *' })
                : text('At', 'time', { type: 'time', required: true })}
            </>
          )}
          {form.when === 'once' && text('Date and time', 'at', { type: 'datetime-local', required: true })}
          {form.when !== 'none' && (
            <>
              {field(
                'Time zone',
                'timeZone',
                <Select
                  id="timeZone"
                  label="Time zone"
                  search="Search time zones"
                  value={form.timeZone}
                  options={[{ value: '', title: "The server's" }, ...zoneOptions(zones, form.timeZone)]}
                  onChange={timeZone => set({ timeZone })}
                />,
              )}
            </>
          )}

          <h2 className="group">More settings</h2>
          {!form.runner &&
            choice('Agent', 'agent', [
              ['', 'The lead chooses'],
              // One the file names that is not there is kept as it is until another is chosen.
              ...(form.agent && !agents.some(agent => agent.name === form.agent) ? [[form.agent, form.agent] as [string, string]] : []),
              ...agents.map(agent => [agent.name, agentName(agent)] as [string, string]),
            ])}
          {text('Most a run may spend, in dollars', 'cap', { type: 'number', min: 0, step: 'any', placeholder: 'no limit of its own' })}
          {text('Hours a run waits for your answer', 'hold', { type: 'number', min: 0, step: 'any', placeholder: '12' })}
          {form.when === 'repeats' && choice('Missed runs', 'catchUp', [['once', 'Run once'], ['skip', 'Skip']])}
          {doers.length > 0 && choice('Done by', 'runner', doers)}
          {form.runner && text('Folder, as a full path on the server', 'folder', { required: true })}

          {!before && (
            <div className="list">
              <Switch label="Release it now" hint="off: it is held until you release it" on={form.release} onChange={release => set({ release })} />
            </div>
          )}
          <p className="problem" role="alert">
            {problem}
          </p>
          <button className="btn go" disabled={busy}>
            Save
          </button>
        </form>
      </div>
    </>
  );
}
