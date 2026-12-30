import { useEffect, useState } from 'react';
import { draftDetails, installTool, Refusal, said, type Named, type ToolDetails } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { placeQuery } from './placeQuery';
import { goInstead } from './route';
import { SecretFields, typedSecrets } from './SecretFields';
import { Select } from './Select';
import { ToolFiles } from './ToolFiles';

/** A folder Enkidu wrote a tool into: all of it is shown, to be read before it is installed. */
export function ToolDraft({ folder, spaces }: { folder: string; spaces: Named[] }) {
  const [read, setRead] = useState<ToolDetails | null>(null);
  const [where, setWhere] = useState('');
  const [values, setValues] = useState<Record<string, string>>({});
  // Set when a tool of the name is there, which the next press replaces.
  const [taken, setTaken] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  useEffect(() => void draftDetails(folder).then(setRead, failure => setProblem(said(failure))), [folder]);

  async function install() {
    setBusy(true);
    setProblem('');
    const names = read!.form!.secrets;
    try {
      await confirmed(() =>
        installTool({ folder, fingerprint: read!.fingerprint!, space: where || null, secrets: typedSecrets(names, values), replace: taken }),
      );
      goInstead(`/tool/${read!.name}${placeQuery(where)}`, 'Installed. Its first use asks you.');
      return;
    } catch (failure) {
      const code = failure instanceof Refusal ? failure.code : undefined;
      setTaken(code === 'already_exists');
      setProblem(saidOfPasskey(failure));
      // It was changed, so what is shown is read again before anything is installed.
      if (code === 'draft_changed') {
        await draftDetails(folder).then(setRead, () => {});
      }
    }

    setBusy(false);
  }

  const form = read?.form;
  return (
    <>
      <PageBar title={read?.name ?? 'Install a tool'} sub="written by Enkidu, not installed" backTo="/skills" />
      <div className="scroll">
        <div className="narrow">
          {read && (
            <>
              {read.problem && <p className="note problem">{read.problem}</p>}
              {form && (
                <div className="card">
                  <h2>What it does</h2>
                  <p>{form.description}</p>
                  <h2>What runs</h2>
                  <pre>{form.command.join(' ')}</pre>
                  <p className="note">
                    {[
                      form.secrets.length > 0 ? `given ${form.secrets.join(', ')}` : 'given no secrets',
                      form.network ? 'may use the network' : 'no network when confined',
                    ].join(' · ')}
                  </p>
                </div>
              )}
              <ToolFiles files={read.files} open />
              {form && !read.problem && (
                <div className="asked">
                  <SecretFields names={form.secrets} states={read.secrets} values={values} onChange={setValues} />
                  {spaces.length > 0 && (
                    <Field label="Works in" id="where">
                      <Select
                        id="where"
                        label="Works in"
                        value={where}
                        options={[{ value: '', title: 'Everywhere' }, ...spaces.map(one => ({ value: one.name, title: one.name }))]}
                        onChange={chosen => {
                          setWhere(chosen);
                          setTaken(false);
                          setProblem('');
                        }}
                      />
                    </Field>
                  )}
                  {taken && <p className="note">Replacing it moves the folder of that tool, with everything in it, into removed/ on the server.</p>}
                  <button type="button" className="btn go" disabled={busy} onClick={() => void install()}>
                    {taken ? 'Replace that tool' : 'Install'}
                  </button>
                  <p className="note">Read the files first. Installing asks you to confirm it is you, and the tool still asks before its first use.</p>
                </div>
              )}
            </>
          )}
          <p className="problem stuck" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
