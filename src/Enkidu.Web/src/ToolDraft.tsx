import { useEffect, useState } from 'react';
import { draftDetails, installTool, Refusal, removeDraft, said, type Named, type ToolDetails } from './api';
import { Diff } from './Diff';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { placeQuery } from './placeQuery';
import { RemoveButton } from './RemoveButton';
import { goInstead } from './route';
import { SecretFields, typedSecrets } from './SecretFields';
import { Select } from './Select';
import { ToolFiles } from './ToolFiles';

/**
 * A folder Enkidu wrote a tool into, to be read before it is installed: all of it for a new tool, and what it changes for
 * the update of one.
 */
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
    const space = update ? update.space : where || null;
    try {
      await confirmed(() =>
        installTool({
          folder,
          fingerprint: read!.fingerprint!,
          space,
          secrets: typedSecrets(names, values),
          replace: taken || update !== null,
          replaces: update?.replaces,
        }),
      );
      goInstead(
        `/tool/${read!.name}${placeQuery(space)}`,
        !update ? 'Installed. Its first use asks you.' : update.approves ? 'Updated, and approved as it is.' : 'Updated. Its first use asks you.',
      );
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

  async function remove() {
    setBusy(true);
    setProblem('');
    try {
      await removeDraft(folder);
      goInstead('/skills', `${read!.name} was removed.`);
    } catch (failure) {
      setProblem(said(failure));
      setBusy(false);
    }
  }

  const form = read?.form;
  const update = read?.update ?? null;
  return (
    <>
      <PageBar
        title={update ? `Update ${read!.name}` : (read?.name ?? 'Install a tool')}
        sub={update ? `written by Enkidu${update.space ? `, for ${update.space}` : ''}` : 'written by Enkidu, not installed'}
        backTo={update ? `/tool/${read!.name}${placeQuery(update.space)}` : '/skills'}
      />
      <div className="scroll">
        <div className="narrow">
          {read && (
            <>
              {read.problem && <p className="note problem">{read.problem}</p>}
              {update && (
                <>
                  <div className="card">
                    {update.why && (
                      <>
                        <h2>Why</h2>
                        <p className="written">{update.why}</p>
                      </>
                    )}
                    <h2>Access</h2>
                    <p>{update.wider.length > 0 ? `Asks for more: ${update.wider.join(', ')}.` : 'Asks for no more than before.'}</p>
                  </div>
                  {update.files.map(file => (
                    <details key={file.path} className="card file-text" open>
                      <summary>{file.path}</summary>
                      {file.diff === null ? (
                        <p className="note">Changed, and cannot be shown as text.</p>
                      ) : (
                        <Diff text={file.diff || 'Only the line endings differ.'} />
                      )}
                    </details>
                  ))}
                </>
              )}
              {form && !update && (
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
              {!update && <ToolFiles files={read.files} open />}
              {form && !read.problem && (
                <div className="asked">
                  <SecretFields names={form.secrets} states={read.secrets} values={values} onChange={setValues} />
                  {!update && spaces.length > 0 && (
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
                    {update ? 'Update' : taken ? 'Replace that tool' : 'Install'}
                  </button>
                  <p className="note">
                    {!update
                      ? 'Read the files first. Installing asks you to confirm it is you, and the tool still asks before its first use.'
                      : `Updating asks you to confirm it is you. It keeps your keys and moves the old version to Removed. ${
                          update.approves ? 'It counts as approving the new version.' : 'The new version asks you before its first use.'
                        }`}
                  </p>
                </div>
              )}
            </>
          )}
          {read && !update && (
            <RemoveButton
              what={read.name}
              warning="It goes to Removed, where you can restore it or delete it for good."
              busy={busy}
              onRemove={() => void remove()}
            />
          )}
          <p className="problem stuck" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
