import { useEffect, useState, type FormEvent } from 'react';
import { documentOf, said, writeDocument } from './api';
import { Field } from './Field';
import { documentChange, documentPath, type DocumentFields } from './libraryFields';
import { PageBar } from './PageBar';
import { goInstead } from './route';

/** A new document, or the text of one. */
export function DocumentForm({ path, spaceId }: { path: string | null; spaceId: string | null }) {
  // What the document says, which the form is compared with; null for a new one, and undefined until it is read.
  const [before, setBefore] = useState<DocumentFields | null | undefined>(path ? undefined : null);
  const [typed, setTyped] = useState('');
  const [form, setForm] = useState<DocumentFields>({ description: '', text: '' });
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  useEffect(() => {
    if (!path) {
      return;
    }

    let wanted = true;
    documentOf(path, spaceId).then(
      ({ info, text }) => {
        if (wanted) {
          setBefore({ description: info.description, text });
          setForm({ description: info.description, text });
        }
      },
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [path, spaceId]);

  const set = (field: keyof DocumentFields) => (event: { target: { value: string } }) =>
    setForm(now => ({ ...now, [field]: event.target.value }));

  async function save(event: FormEvent) {
    event.preventDefault();
    const asked = documentChange(form, before ?? null);
    setDone('');
    setProblem('');
    if (!asked) {
      setDone('Nothing was changed.');
      return;
    }

    setBusy(true);
    try {
      if (path) {
        const { message } = await writeDocument('PATCH', path, spaceId, asked);
        setDone(message);
        setBefore({ ...form });
      } else {
        const made = documentPath(typed);
        const { message } = await writeDocument('POST', made, spaceId, asked);
        goInstead(`/doc?path=${encodeURIComponent(made)}${spaceId ? `&space=${spaceId}` : ''}`, message);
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
        title={path ? `${path}.md` : 'New document'}
        sub={path ? 'edit' : undefined}
        backTo={spaceId ? `/knowledge?space=${spaceId}` : '/knowledge'}
      />
      <div className="scroll">
        <div className="narrow">
          {before !== undefined && (
            <form className="asked" onSubmit={save}>
              {!path && (
                <Field label="Path" id="path">
                  <input
                    id="path"
                    className="input"
                    required
                    autoCapitalize="off"
                    placeholder="career/cv"
                    value={typed}
                    onChange={event => setTyped(event.target.value)}
                  />
                </Field>
              )}
              <Field label="What it holds and when it matters" id="description">
                <input id="description" className="input" required value={form.description} onChange={set('description')} />
              </Field>
              <Field label="Text" id="text">
                <textarea id="text" className="input" rows={14} required value={form.text} onChange={set('text')} />
              </Field>
              <button className="btn go" disabled={busy}>
                Save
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
        </div>
      </div>
    </>
  );
}
