import { useEffect, useState, type FormEvent } from 'react';
import { removeTool, said, saveTool, toolDetails, type Named, type ToolDetails } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { placeQuery } from './placeQuery';
import { RemoveButton } from './RemoveButton';
import { goInstead, told } from './route';
import { SecretFields, typedSecrets } from './SecretFields';
import { Select } from './Select';
import { Switch } from './Switch';
import { argumentsOf, schemaOf, scriptOf, secretsOf, type Argument, type ArgumentType } from './toolFields';
import { ToolFiles } from './ToolFiles';

const template = `import json, sys

given = json.load(sys.stdin)
print("You gave:", given)
`;

interface Fields {
  about: string;
  program: string;
  args: string;
  secrets: string;
  network: boolean;
  seconds: string;
  /** Null when the schema says more than the rows can, and is kept as it is. */
  rows: Argument[] | null;
  parameters: unknown;
}

const empty: Fields = {
  about: '',
  program: 'python3',
  args: 'run.py',
  secrets: '',
  network: false,
  seconds: '60',
  rows: [],
  parameters: null,
};

const types: { value: ArgumentType; title: string }[] = [
  { value: 'string', title: 'Text' },
  { value: 'integer', title: 'Whole number' },
  { value: 'number', title: 'Number' },
  { value: 'boolean', title: 'Yes or no' },
];

const trusted: Record<string, string> = {
  new: 'Not approved yet, so its first use asks you.',
  changed: 'Changed since it was last approved, so the next use asks you first.',
  trusted: 'Approved as it is. A change makes the next use ask you again.',
};

/** A custom tool of yours: a new one when there is no name. */
export function Tool({ name, space, spaces }: { name: string | null; space: string | null; spaces: Named[] }) {
  const [read, setRead] = useState<ToolDetails | null>(null);
  const [fields, setFields] = useState<Fields | null>(name ? null : empty);
  const [saved, setSaved] = useState('');
  const [called, setCalled] = useState(name ?? '');
  const [where, setWhere] = useState(space ?? '');
  // The scripts as typed, by file, so that naming another file does not carry one's text into it.
  const [scripts, setScripts] = useState<Record<string, string>>({});
  const [values, setValues] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(told);
  const [problem, setProblem] = useState('');

  function show(details: ToolDetails) {
    setRead(details);
    setScripts({});
    setValues({});
    const { form } = details;
    if (form) {
      const shown: Fields = {
        about: form.description,
        program: form.command[0] ?? '',
        args: form.command.slice(1).join('\n'),
        secrets: form.secrets.join(', '),
        network: form.network,
        seconds: String(form.timeoutSeconds),
        rows: argumentsOf(form.parameters),
        parameters: form.parameters,
      };
      setFields(shown);
      setSaved(JSON.stringify(shown));
    } else {
      setFields(null);
    }
  }

  useEffect(() => {
    if (name) {
      toolDetails(name, space).then(show, failure => setProblem(said(failure)));
    }
  }, [name, space]);

  async function attempt(action: () => Promise<void>) {
    setBusy(true);
    setDone('');
    setProblem('');
    try {
      await action();
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  const command = fields ? [fields.program.trim(), ...fields.args.split('\n').filter(line => line.trim())] : [];
  const held = read?.files ?? [];
  const script = scriptOf(
    command,
    held.map(file => file.path),
  );
  const file = held.find(one => one.path === script);
  const scriptText = script === null ? '' : (scripts[script] ?? (file ? file.text : name ? '' : template));
  const secretNames = secretsOf(fields?.secrets ?? '');
  const changed =
    !!fields &&
    (!name ||
      JSON.stringify(fields) !== saved ||
      Object.entries(scripts).some(([path, text]) => text !== held.find(one => one.path === path)?.text) ||
      Object.keys(typedSecrets(secretNames, values)).length > 0);

  function save(event: FormEvent) {
    event.preventDefault();
    const tool = called.trim();
    const form = {
      description: fields!.about.trim(),
      command,
      parameters: fields!.rows ? schemaOf(fields!.rows) : fields!.parameters,
      secrets: secretNames,
      timeoutSeconds: Number(fields!.seconds) || 60,
      network: fields!.network,
    };
    // A script is written when it was typed in, or for a new tool, which needs one.
    const written = script !== null && scriptText !== null && (scripts[script] !== undefined || !name);
    void attempt(async () => {
      const details = await confirmed(() =>
        saveTool(tool, where || null, {
          form,
          scriptFile: written ? script : null,
          scriptText: written ? scriptText : null,
          secrets: typedSecrets(secretNames, values),
          create: !name,
        }),
      );
      if (name) {
        show(details);
        setDone('Saved.');
      } else {
        goInstead(`/tool/${tool}${placeQuery(where)}`, 'Saved. Its first use asks you.');
      }
    });
  }

  const remove = () =>
    attempt(async () => {
      await confirmed(() => removeTool(name!, space));
      goInstead('/skills', `${name} was removed.`);
    });

  const set = (some: Partial<Fields>) => setFields({ ...fields!, ...some });
  const row = (at: number, some: Partial<Argument>) =>
    set({ rows: fields!.rows!.map((one, index) => (index === at ? { ...one, ...some } : one)) });

  return (
    <>
      <PageBar title={name ?? 'Add a tool'} sub={name ? (space ? `custom tool in ${space}` : 'custom tool') : undefined} backTo="/skills" />
      <div className="scroll">
        <div className="narrow">
          {read?.problem && <p className="note problem">{read.problem}</p>}
          {read?.draft && (
            <div className="card">
              <h2>Enkidu wrote an update</h2>
              <p className="note">It is not installed yet.</p>
              <a className="btn go" href={`#/tooldraft?${new URLSearchParams({ folder: read.draft })}`}>
                See what changes
              </a>
            </div>
          )}
          {fields && (
            <form className="asked" onSubmit={save}>
              {!name && (
                <>
                  <Field label="Name" id="name" hint="Lowercase letters, digits and hyphens. The model calls it by this.">
                    <input id="name" className="input" autoCapitalize="off" autoComplete="off" value={called} onChange={event => setCalled(event.target.value)} />
                  </Field>
                  {spaces.length > 0 && (
                    <Field label="Works in" id="where">
                      <Select
                        id="where"
                        label="Works in"
                        value={where}
                        options={[{ value: '', title: 'Everywhere' }, ...spaces.map(one => ({ value: one.name, title: one.name }))]}
                        onChange={setWhere}
                      />
                    </Field>
                  )}
                </>
              )}
              <Field label="What it does" id="about" hint="The model reads this to decide when to use it.">
                <input id="about" className="input" value={fields.about} onChange={event => set({ about: event.target.value })} />
              </Field>
              <Field label="Program" id="program">
                <input id="program" className="input" autoCapitalize="off" autoComplete="off" value={fields.program} onChange={event => set({ program: event.target.value })} />
              </Field>
              <Field label="Its arguments" id="args" hint="One a line. It runs in the tool's folder.">
                <textarea id="args" className="input code" rows={Math.max(2, fields.args.split('\n').length)} autoCapitalize="off" spellCheck={false} value={fields.args} onChange={event => set({ args: event.target.value })} />
              </Field>
              {script !== null &&
                (scriptText === null ? (
                  <p className="note">{script} cannot be shown as text, so it is kept as it is.</p>
                ) : (
                  <Field label={`Script, ${script}`} id="script" hint="The model's arguments arrive as JSON on its standard input.">
                    <textarea
                      id="script"
                      className="input code"
                      rows={12}
                      autoCapitalize="off"
                      spellCheck={false}
                      value={scriptText}
                      onChange={event => setScripts({ ...scripts, [script]: event.target.value })}
                    />
                  </Field>
                ))}
              <h2 className="group">What the model gives it</h2>
              {fields.rows === null ? (
                <p className="note">Its arguments were written by hand in TOOL.md, and are kept as they are.</p>
              ) : (
                <>
                  {fields.rows.map((one, at) => (
                    <fieldset key={at} className="card argument" aria-label={`Argument ${at + 1}`}>
                      <input className="input" aria-label="Name of the argument" placeholder="name" autoCapitalize="off" value={one.name} onChange={event => row(at, { name: event.target.value })} />
                      <Select
                        id={`type-${at}`}
                        label="Kind of the argument"
                        value={one.type}
                        options={types}
                        onChange={type => row(at, { type: type as ArgumentType })}
                      />
                      <input className="input" aria-label="What it is" placeholder="what it is" value={one.about} onChange={event => row(at, { about: event.target.value })} />
                      <div className="list">
                        <Switch label="Needed" hint="a call without it is refused" on={one.required} onChange={required => row(at, { required })} />
                      </div>
                      <button type="button" className="quiet" onClick={() => set({ rows: fields.rows!.filter((_, index) => index !== at) })}>
                        Take out
                      </button>
                    </fieldset>
                  ))}
                  <button type="button" className="btn" onClick={() => set({ rows: [...fields.rows!, { name: '', type: 'string', about: '', required: true }] })}>
                    Add an argument
                  </button>
                </>
              )}
              <Field label="Secrets it is given" id="secrets" hint="Names, such as INVOICE_KEY. Enkidu's own keys are refused.">
                <input id="secrets" className="input" autoCapitalize="characters" autoComplete="off" value={fields.secrets} onChange={event => set({ secrets: event.target.value })} />
              </Field>
              <SecretFields names={secretNames} states={read?.secrets ?? []} values={values} onChange={setValues} />
              <div className="list">
                <Switch label="May use the network" hint="when it runs confined" on={fields.network} onChange={network => set({ network })} />
              </div>
              <Field label="Time limit, in seconds" id="seconds">
                <input id="seconds" className="input" inputMode="numeric" value={fields.seconds} onChange={event => set({ seconds: event.target.value })} />
              </Field>
              {read?.trust && (
                <div className="card">
                  <h2>Trust</h2>
                  <p>{trusted[read.trust]}</p>
                </div>
              )}
              {changed && (
                <button className="btn go" disabled={busy}>
                  Save
                </button>
              )}
              <p className="note">Saving asks you to confirm it is you.</p>
            </form>
          )}
          {read && <ToolFiles files={fields ? held.filter(one => one.path !== script && one.path !== 'TOOL.md') : held} />}
          {name && read && (
            <RemoveButton
              what={name}
              warning="It goes to Removed, with the folder Enkidu wrote it in, where you can restore it or delete it for good."
              busy={busy}
              onRemove={() => void remove()}
            />
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem stuck" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
