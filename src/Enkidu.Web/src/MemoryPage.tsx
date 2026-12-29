import { useEffect, useState, type FormEvent } from 'react';
import { memoryText, said, saveMemory } from './api';
import { memoryQuery, namesOfMemory } from './memoryNames';
import { PageBar } from './PageBar';

/** One memory file, read and changed as a whole. */
export function MemoryPage({ target, space, agent }: { target: string; space: string | null; agent: string | null }) {
  const file = { target, space, agent };
  const query = memoryQuery(file);
  const { title, sub } = namesOfMemory(file);
  // What the file holds, which what is typed is saved over only if it still does.
  const [before, setBefore] = useState<string | null>(null);
  const [typed, setTyped] = useState('');
  const [limit, setLimit] = useState(0);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  useEffect(() => {
    let wanted = true;
    memoryText(query).then(
      read => {
        if (wanted) {
          setBefore(read.text);
          setTyped(read.text);
          setLimit(read.limit);
        }
      },
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [query]);

  async function save(event: FormEvent) {
    event.preventDefault();
    setDone('');
    setProblem('');
    setBusy(true);
    try {
      const saved = await saveMemory(query, typed, before!);
      setBefore(saved.text);
      setTyped(saved.text);
      setDone('Saved.');
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar title={title} sub={sub} backTo="/memory" />
      <div className="scroll">
        <div className="narrow">
          {before !== null && (
            <form className="asked" onSubmit={save}>
              <textarea
                className="input"
                aria-label={title}
                rows={16}
                value={typed}
                onChange={event => setTyped(event.target.value)}
              />
              <p className={typed.length > limit ? 'problem' : 'note'}>
                {typed.length} of {limit} characters
              </p>
              {typed !== before && (
                <button className="btn go" disabled={busy}>
                  Save
                </button>
              )}
            </form>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
